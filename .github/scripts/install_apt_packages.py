"""Install apt packages for CI from cached archives, and limit every network step in time (#242).

apt's own timeout ends a silent connection but not a slow one: a mirror that sent a few bytes at a time held one CI
run until its job limit. So a run installs the archives that an earlier run cached, and apt sees no package source
while it does, so that install cannot use the network. Only a cache miss downloads, into the cache, and each network
step has a wall-clock limit. A miss then installs from the cache in the same way as a hit, so CI caches only archives
that installed.
"""

from __future__ import annotations

import argparse
import math
import os
import signal
import subprocess
import sys
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING, Protocol

if TYPE_CHECKING:
    from collections.abc import Sequence

MANIFEST = "packages.txt"
# What this script and apt write into the cache. The cache is cleared only when it holds nothing else.
CACHE_ENTRIES = (MANIFEST, "partial", "lock")
DOWNLOAD_ATTEMPTS = 3
KILL_GRACE = 5.0
TIDY_SECONDS = 30.0
QUERY_SECONDS = 10.0
# GNU timeout exits 124 when the command stops on TERM. Its manual gives 137 when it must kill the command, but it kills
# its own process group, itself included, so the caller sees -SIGKILL.
TIMED_OUT = (124, 137, -signal.SIGKILL)
# A mirror that does not answer fails over to the next one in 15 s.
APT_NETWORK = (
    "-o",
    "Acquire::Retries=2",
    "-o",
    "Acquire::http::Timeout=15",
    "-o",
    "Acquire::https::Timeout=15",
    "-o",
    "Acquire::Languages=none",
)
# --fix-broken lets a later step repair what a failed install left half configured.
APT_INSTALL = ("apt-get", "install", "--yes", "--no-install-recommends", "--fix-broken")


@dataclass(frozen=True)
class Result:
    """How one bounded command ended."""

    returncode: int
    seconds: float

    @property
    def ok(self) -> bool:
        return self.returncode == 0

    @property
    def timed_out(self) -> bool:
        return self.returncode in TIMED_OUT


@dataclass(frozen=True)
class Limits:
    """Wall-clock limits, in seconds, for each kind of step."""

    install: float = 60.0
    network: float = 120.0

    def worst_case(self) -> float:
        """The longest a run can take, when every step runs to its limit and then to the kill grace."""
        # A cached install that fails, every download attempt, one list refresh, the tidy step, and the last install.
        installs = 2 * self.install
        network = (DOWNLOAD_ATTEMPTS + 1) * self.network
        kills = (2 + DOWNLOAD_ATTEMPTS + 1 + 1) * KILL_GRACE
        # A state query before the first install and after each install.
        return installs + network + TIDY_SECONDS + kills + 3 * QUERY_SECONDS


class System(Protocol):
    """The machine that the packages go on."""

    # Run a command as root, stopped after `limit` seconds, with its output in the log.
    def run(self, command: Sequence[str], limit: float) -> Result: ...

    # The dpkg state of each package that dpkg knows, such as `installed`.
    def states(self, packages: Sequence[str]) -> list[str]: ...


def bounded(command: Sequence[str], limit: float, *, root: bool, grace: float) -> list[str]:
    """The command line that runs `command` as root, killed `grace` seconds after `limit`."""
    prefix = [] if root else ["sudo"]
    return [*prefix, "timeout", f"--kill-after={grace:g}", f"{limit:g}", *command]


@dataclass(frozen=True)
class Host:
    """This machine. A command writes to the log directly: a pipe could stay open after the command stops."""

    grace: float = KILL_GRACE

    def run(self, command: Sequence[str], limit: float) -> Result:
        line = bounded(command, limit, root=os.geteuid() == 0, grace=self.grace)
        sys.stdout.flush()
        start = time.monotonic()
        ended = subprocess.run(line, check=False)  # noqa: S603 - fixed commands built by this script.
        return Result(ended.returncode, time.monotonic() - start)

    def states(self, packages: Sequence[str]) -> list[str]:
        query = ["dpkg-query", "--show", "--showformat=${db:Status-Status}\\n", *packages]
        try:
            ended = subprocess.run(  # noqa: S603 - a fixed query.
                query,
                capture_output=True,
                text=True,
                errors="replace",
                timeout=QUERY_SECONDS,
                check=False,
            )
        except subprocess.TimeoutExpired:
            print(f"::warning::dpkg-query stopped at its {QUERY_SECONDS:g} s limit.")
            return []
        return ended.stdout.split()


def all_installed(packages: Sequence[str], system: System) -> bool:
    states = system.states(packages)
    return len(states) == len(packages) and all(state == "installed" for state in states)


def describe(step: str, result: Result, limit: float) -> str:
    if result.timed_out:
        return f"{step} stopped at its {limit:g} s limit"
    if result.ok:
        return f"{step} ended, but left a package not installed"
    return f"{step} failed with exit code {result.returncode} after {result.seconds:.0f} s"


def offline_sources(directory: Path) -> list[str]:
    """apt options that show apt no package source, so that it can use only the archives it gets on its command line."""
    (directory / "sources.list").touch()
    (directory / "sources.list.d").mkdir()
    (directory / "lists" / "partial").mkdir(parents=True)
    return [
        "-o",
        f"Dir::Etc::SourceList={directory / 'sources.list'}",
        "-o",
        f"Dir::Etc::SourceParts={directory / 'sources.list.d'}",
        "-o",
        f"Dir::State::Lists={directory / 'lists'}",
        "-o",
        "Dir::Cache::pkgcache=",
        "-o",
        "Dir::Cache::srcpkgcache=",
    ]


def install_command(archives: Sequence[Path], sources: Path) -> list[str]:
    """Install archive files with apt. Unlike one `dpkg --install`, apt configures a pre-dependency first."""
    return [*APT_INSTALL, *offline_sources(sources), *(str(archive) for archive in archives)]


def install_archives(archives: Sequence[Path], system: System, limit: float) -> Result:
    with tempfile.TemporaryDirectory(prefix="apt-offline-") as sources:
        return system.run(install_command(archives, Path(sources)), limit)


def cached_archives(packages: Sequence[str], cache: Path) -> list[Path]:
    archives = sorted(cache.glob("*.deb"))
    manifest = cache / MANIFEST
    if not archives or not manifest.is_file():
        print(f"No cached archives in {cache}; downloading.")
        return []
    if manifest.read_text(encoding="utf-8").split() != list(packages):
        print(f"The cache in {cache} holds other packages; downloading.")
        return []
    return archives


def clear(cache: Path) -> bool:
    """Empty the cache of archives and its manifest. Refuse a folder that holds anything else."""
    if cache.exists():
        other = [
            p.name for p in cache.iterdir() if p.suffix != ".deb" and p.name not in CACHE_ENTRIES
        ]
        if other:
            print(
                f"::error::{cache} holds {', '.join(sorted(other))}, so it is not an archive cache."
            )
            return False
    cache.mkdir(parents=True, exist_ok=True)
    for archive in cache.glob("*.deb"):
        archive.unlink()
    (cache / MANIFEST).unlink(missing_ok=True)
    return True


def download(packages: Sequence[str], cache: Path, system: System, limits: Limits) -> list[Path]:
    """Download the archives that the packages need into an empty cache, and return them."""
    if not clear(cache):
        return []
    # Root downloads, because apt's sandbox user may not be able to enter the cache folder.
    fetch = [
        *APT_INSTALL,
        "--download-only",
        "-o",
        f"Dir::Cache::Archives={cache}/",
        "-o",
        "APT::Sandbox::User=root",
        *APT_NETWORK,
        *packages,
    ]
    try:
        if not fetch_with_retries(fetch, system, limits.network):
            return []
    finally:
        # apt leaves a lock and a partial folder that only root can read, and the cache must hold only archives.
        system.run(["rm", "-rf", "--", str(cache / "partial"), str(cache / "lock")], TIDY_SECONDS)
    (cache / MANIFEST).write_text(" ".join(packages) + "\n", encoding="utf-8")
    return sorted(cache.glob("*.deb"))


def fetch_with_retries(fetch: Sequence[str], system: System, limit: float) -> bool:
    refreshed = False
    for attempt in range(1, DOWNLOAD_ATTEMPTS + 1):
        result = system.run(fetch, limit)
        if result.ok:
            return True
        what = describe(f"Download attempt {attempt} of {DOWNLOAD_ATTEMPTS}", result, limit)
        if result.timed_out:
            # A new connection can get past a stalled transfer, and apt keeps each archive that it finished.
            print(f"::warning::{what}.")
            continue
        if refreshed:
            print(f"::error::{what}, with refreshed package lists.")
            return False
        if attempt == DOWNLOAD_ATTEMPTS:
            print(f"::error::{what}, and no attempt is left to use refreshed lists.")
            return False
        # The image's package lists can name versions that the mirror has since removed. A failed list from another
        # source does not stop the refresh: the next download attempt shows whether the lists now work.
        print(f"::warning::{what}; refreshing the package lists.")
        update = system.run(["apt-get", "update", *APT_NETWORK], limit)
        if update.timed_out:
            print(f"::error::{describe('Refreshing the package lists', update, limit)}.")
            return False
        refreshed = True
    print(f"::error::The download did not finish in {DOWNLOAD_ATTEMPTS} attempts.")
    return False


def install(packages: Sequence[str], cache: Path, system: System, limits: Limits) -> int:
    names = " ".join(packages)
    if all_installed(packages, system):
        print(f"{names} already installed.")
        return 0
    cached = cached_archives(packages, cache)
    if cached:
        result = install_archives(cached, system, limits.install)
        if result.ok and all_installed(packages, system):
            print(
                f"Installed {names} from {len(cached)} cached archives in {result.seconds:.0f} s, with no network."
            )
            return 0
        what = describe("Installing the cached archives", result, limits.install)
        if result.timed_out:
            print(f"::error::{what}.")
            return 1
        print(f"::warning::{what}; downloading them again.")
    downloaded = download(packages, cache, system, limits)
    if not downloaded:
        print(f"::error::Could not download the archives for {names} (#242).")
        return 1
    result = install_archives(downloaded, system, limits.install)
    if result.ok and all_installed(packages, system):
        print(
            f"Installed {names} from {len(downloaded)} downloaded archives, and cached them in {cache}."
        )
        return 0
    print(f"::error::{describe('Installing the downloaded archives', result, limits.install)}.")
    return 1


def seconds(text: str) -> float:
    """A positive, finite number of seconds: GNU timeout treats 0 as no limit."""
    value = float(text)
    if not (math.isfinite(value) and value > 0):
        message = f"{text} is not a positive, finite number of seconds"
        raise argparse.ArgumentTypeError(message)
    return value


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--cache", type=Path, required=True, help="Folder that holds the cached archives."
    )
    parser.add_argument(
        "--install-seconds",
        type=seconds,
        default=Limits.install,
        help="Wall-clock limit for each install.",
    )
    parser.add_argument(
        "--network-seconds",
        type=seconds,
        default=Limits.network,
        help="Wall-clock limit for each download attempt and for the list refresh.",
    )
    parser.add_argument("packages", nargs="+")
    args = parser.parse_args(argv)
    limits = Limits(install=args.install_seconds, network=args.network_seconds)
    packages: list[str] = args.packages
    cache: Path = args.cache
    return install(packages, cache.expanduser().resolve(), Host(), limits)


if __name__ == "__main__":
    sys.exit(main())
