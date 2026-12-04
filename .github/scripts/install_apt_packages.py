"""Install apt packages for CI from cached archives, and limit every network step in time (#242).

apt's own timeout ends a silent connection but not a slow one, and apt goes to the next mirror only when a mirror
fails, not when it is slow. A mirror that sent a few bytes at a time held one CI run until its job limit, and later
stopped a cache miss. So a run installs the archives that an earlier run cached, and apt sees no package source while
it does, so that install cannot use the network. Only a cache miss downloads: apt names each archive, its size and its
SHA-256 from its signed package lists, and curl downloads it from the runner's mirrors. A transfer that stays slower
than MIN_RATE goes to the next mirror. A miss then installs from the cache in the same way as a hit, so CI caches only
archives that installed.
"""

from __future__ import annotations

import argparse
import hashlib
import math
import os
import shutil
import signal
import subprocess
import sys
import tempfile
import time
from dataclasses import dataclass
from pathlib import Path
from typing import TYPE_CHECKING, Protocol
from urllib.parse import unquote

if TYPE_CHECKING:
    from collections.abc import Sequence

MANIFEST = "packages.txt"
PARTIAL = "partial"
# What this script writes into the cache. The cache is cleared only when it holds nothing else.
CACHE_ENTRIES = (MANIFEST, PARTIAL)
KILL_GRACE = 5.0
QUERY_SECONDS = 10.0
# A transfer that stays below MIN_RATE bytes a second for SLOW_SECONDS goes to the next mirror. In run 47275412883 the
# first mirror sent 30 to 65 KB/s; in run 47252483708 the next one sent 1.3 MB/s. At MIN_RATE, the profiler's 29.5 MB
# must still fit in the download budget after every mirror but one was found slow; a test checks this.
MIN_RATE = 256 * 1024
SLOW_SECONDS = 15.0
CONNECT_SECONDS = 10.0
# GNU timeout exits 124 when the command stops on TERM. Its manual gives 137 when it must kill the command, but it kills
# its own process group, itself included, so the caller sees -SIGKILL.
TIMED_OUT = (124, 137, -signal.SIGKILL)
CURL_HTTP_ERROR = 22
CURL_TOO_SLOW = 28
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
MIRROR_FILE = "mirror+file:"
DPKG_STATUS = Path("/var/lib/dpkg/status")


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
    """Wall-clock limits, in seconds: each install, the package list refresh, and all downloads of one run together."""

    install: float = 60.0
    network: float = 120.0
    download: float = 300.0

    def worst_case(self) -> float:
        """The longest a run can take, when every step runs to its limit and then to the kill grace."""
        # A cached install that fails, the downloads, the mirror file rewrite and the list refresh, and the last
        # install. The downloads share one budget, and each gets what is left of it, so only the last one can run on
        # into its kill grace.
        bounded = 2 * self.install + self.download + QUERY_SECONDS + self.network
        # Three state queries, and two queries to plan each of the two download rounds.
        queries = (3 + 2 * 2) * QUERY_SECONDS
        return bounded + 5 * KILL_GRACE + queries


@dataclass(frozen=True)
class Archive:
    """An archive that apt needs: its name in the cache, its path in the archive pool, and what it must match."""

    name: str
    pool: str
    size: int
    sha256: str
    source: str
    mirrors: tuple[str, ...]


class System(Protocol):
    """The machine that the packages go on."""

    # Run a command as root, stopped after `limit` seconds, with its output in the log.
    def run(self, command: Sequence[str], limit: float) -> Result: ...

    # Run a local query as this user, and return what it prints, or None when it fails.
    def output(self, command: Sequence[str]) -> str | None: ...

    # Download `url` into `target` as this user, stopped after `limit` seconds or when it stays too slow.
    def fetch(self, url: str, target: Path, limit: float) -> Result: ...


def bounded(command: Sequence[str], limit: float, *, sudo: bool, grace: float) -> list[str]:
    """The command line that runs `command`, killed `grace` seconds after `limit`."""
    prefix = ["sudo"] if sudo else []
    return [*prefix, "timeout", f"--kill-after={grace:g}", f"{limit:g}", *command]


@dataclass(frozen=True)
class Host:
    """This machine. A command writes to the log directly: a pipe could stay open after the command stops."""

    grace: float = KILL_GRACE
    min_rate: int = MIN_RATE
    slow_seconds: float = SLOW_SECONDS

    def run(self, command: Sequence[str], limit: float) -> Result:
        return self.bounded(command, limit, sudo=os.geteuid() != 0)

    def output(self, command: Sequence[str]) -> str | None:
        try:
            ended = subprocess.run(  # noqa: S603 - fixed apt and dpkg queries built by this script.
                command,
                stdout=subprocess.PIPE,
                text=True,
                errors="replace",
                timeout=QUERY_SECONDS,
                check=False,
            )
        except subprocess.TimeoutExpired:
            print(f"::warning::{command[0]} stopped at its {QUERY_SECONDS:g} s limit.")
            return None
        return ended.stdout if ended.returncode == 0 else None

    def fetch(self, url: str, target: Path, limit: float) -> Result:
        # curl ends a transfer that stays slower than min_rate for slow_seconds with exit code 28.
        command = [
            "curl",
            "--fail",
            "--silent",
            "--show-error",
            "--location",
            "--proto",
            "=http,https",
            "--proto-redir",
            "=http,https",
            "--connect-timeout",
            f"{CONNECT_SECONDS:g}",
            "--speed-limit",
            str(self.min_rate),
            "--speed-time",
            f"{self.slow_seconds:g}",
            "--max-time",
            f"{limit:g}",
            "--output",
            str(target),
            url,
        ]
        return self.bounded(command, limit, sudo=False)

    def bounded(self, command: Sequence[str], limit: float, *, sudo: bool) -> Result:
        line = bounded(command, limit, sudo=sudo, grace=self.grace)
        sys.stdout.flush()
        start = time.monotonic()
        ended = subprocess.run(line, check=False)  # noqa: S603 - fixed commands built by this script.
        return Result(ended.returncode, time.monotonic() - start)


def all_installed(packages: Sequence[str], system: System) -> bool:
    shown = system.output(
        ["dpkg-query", "--show", "--showformat=${db:Status-Status}\\n", *packages]
    )
    states = shown.split() if shown is not None else []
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
    """Remove the cache's manifest, so that it is not saved until a download completes it.

    Refuse a folder that holds anything but archives and the files this script writes. The archives stay: the download
    keeps each one that matches apt's lists, and removes the rest.
    """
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
    (cache / MANIFEST).unlink(missing_ok=True)
    return True


def mirror_list(base: str) -> list[str]:
    """The mirrors behind an apt source: the entries of its mirror file by priority, or the source itself."""
    if not base.startswith(MIRROR_FILE):
        return [base] if base.startswith(("http://", "https://")) else []
    try:
        lines = Path(base[len(MIRROR_FILE) :]).read_text(encoding="utf-8").splitlines()
    except OSError as error:
        print(f"::warning::Cannot read the mirror list {base}: {error}.")
        return []
    entries: list[tuple[int, int, str]] = []
    for order, line in enumerate(lines):
        words = line.split()
        # Comments and other kinds of mirror are not HTTP mirrors.
        if not words or not words[0].startswith(("http://", "https://")):
            continue
        given = [word.split(":", 1)[1] for word in words[1:] if word.startswith("priority:")]
        priority = int(given[0]) if given and given[0].isdigit() else sys.maxsize
        entries.append((priority, order, words[0].rstrip("/")))
    return [url for _, _, url in sorted(entries)]


def hashes(names: Sequence[str], system: System) -> dict[str, str] | None:
    """The SHA-256 of each archive file in apt's lists, by its path in the pool."""
    # `--print-uris` gives only MD5 sums, so read the stronger sum from the package records.
    wanted: list[str] = []
    for name in names:
        parts = name.removesuffix(".deb").split("_")
        if len(parts) != 3:
            print(
                f"::error::{name} is not an archive name of the form package_version_architecture.deb."
            )
            return None
        wanted.append(f"{parts[0]}={unquote(parts[1])}")
    shown = system.output(["apt-cache", "show", *wanted])
    if shown is None:
        print("::error::apt could not show the package records of the archives.")
        return None
    found: dict[str, str] = {}
    for record in shown.split("\n\n"):
        fields: dict[str, str] = {}
        for line in record.splitlines():
            key, separator, value = line.partition(": ")
            if separator and not key.startswith(" "):
                fields[key] = value
        if "Filename" in fields and "SHA256" in fields:
            found[fields["Filename"]] = fields["SHA256"]
    return found


def plan(packages: Sequence[str], system: System, status: Path | None) -> list[Archive] | None:
    """The archives that apt must download to install the packages, from the image's own package lists.

    `status` is a copy of dpkg's status from before any install, so that a failed install that left some packages
    installed cannot make the plan, and then the cache, miss their archives.
    """
    state = ["-o", f"Dir::State::status={status}"] if status is not None else []
    with tempfile.TemporaryDirectory(prefix="apt-plan-") as empty:
        uris = system.output(
            [
                *APT_INSTALL,
                "--download-only",
                "--print-uris",
                "-qq",
                "-o",
                f"Dir::Cache::Archives={empty}/",
                "-o",
                "Debug::NoLocking=1",
                *state,
                *packages,
            ]
        )
    if uris is None:
        print("::error::apt could not name the archives that the packages need.")
        return None
    # Each line is `'URI' name size hash`, and the URI ends in the archive's path in the pool.
    lines = [line.split() for line in uris.splitlines() if line.startswith("'")]
    if not lines:
        print("::error::apt needs no archive for the packages, but they are not installed.")
        return None
    found = hashes([words[1] for words in lines], system)
    if found is None:
        return None
    archives: list[Archive] = []
    for words in lines:
        uri = words[0].strip("'")
        base, separator, pool = uri.partition("/pool/")
        pool = f"pool/{pool}"
        mirrors = tuple(mirror_list(base)) if separator else ()
        sha256 = found.get(unquote(pool))
        if not mirrors or sha256 is None:
            print(
                f"::error::apt names {uri}, with no HTTP mirror or no SHA-256 to check it against."
            )
            return None
        archives.append(Archive(words[1], pool, int(words[2]), sha256, base, mirrors))
    return archives


def digest(path: Path) -> str:
    sha256 = hashlib.sha256()
    with path.open("rb") as stream:
        for block in iter(lambda: stream.read(1 << 20), b""):
            sha256.update(block)
    return sha256.hexdigest()


def problem(result: Result, part: Path, archive: Archive, limit: float) -> str | None:
    """Why a downloaded file cannot be used, or None when it matches what apt's lists expect."""
    if result.timed_out:
        return f"stopped at its {limit:g} s limit"
    if result.returncode == CURL_TOO_SLOW:
        return "too slow, or past its time limit"
    if result.returncode == CURL_HTTP_ERROR:
        return "the mirror refused it"
    if not result.ok:
        return f"curl failed with exit code {result.returncode}"
    size = part.stat().st_size if part.is_file() else -1
    if size != archive.size:
        return f"{size} bytes, but apt's lists give {archive.size}"
    if digest(part) != archive.sha256:
        return "its SHA-256 does not match apt's lists"
    return None


def fetch_all(
    archives: Sequence[Archive],
    cache: Path,
    system: System,
    budget: float,
    spent: float,
    order: list[str],
) -> tuple[str, float]:
    """Download every archive that the cache does not hold into it, from the `budget` seconds of which `spent` are used.

    `order` holds the mirrors in the order to try them, and lasts for the whole run: a mirror that fails moves to the
    end, so that the next archives try it last. Returns `done`, `stale` or `failed`, and the seconds used in all.
    """
    partial = cache / PARTIAL
    partial.mkdir(exist_ok=True)
    order.extend(m for archive in archives for m in archive.mirrors if m not in order)
    missing = [
        a for a in archives if not (cache / a.name).is_file() or digest(cache / a.name) != a.sha256
    ]
    megabytes = sum(archive.size for archive in missing) / 1e6
    print(
        f"Downloading {len(missing)} of {len(archives)} archives ({megabytes:.1f} MB) from {', '.join(order)}."
    )
    for archive in missing:
        target = cache / archive.name
        refused = True
        for mirror in [mirror for mirror in order if mirror in archive.mirrors]:
            left = budget - spent
            if left <= 0:
                print(f"::error::The downloads used their {budget:g} s budget.")
                return "failed", spent
            part = partial / archive.name
            result = system.fetch(f"{mirror}/{archive.pool}", part, left)
            spent += result.seconds
            why = problem(result, part, archive, left)
            if why is None:
                part.replace(target)
                break
            part.unlink(missing_ok=True)
            print(f"::warning::{archive.name} from {mirror}: {why}; trying the next mirror.")
            if result.returncode != CURL_HTTP_ERROR:
                refused = False
                order.remove(mirror)
                order.append(mirror)
        else:
            print(f"::error::No mirror gave {archive.name}.")
            return ("stale" if refused else "failed"), spent
    print(
        f"Downloaded and checked {len(missing)} archives; the downloads took {spent:.0f} s in all."
    )
    return "done", spent


def prefer(archives: Sequence[Archive], order: Sequence[str], system: System) -> None:
    """Give the mirrors in each mirror file that apt reads the priorities of `order`.

    apt's refresh goes to the next mirror only when one fails, so it starts with the mirror that worked for this run.
    The file keeps its path, so the names of the package lists stay the same.
    """
    rank = {mirror: index for index, mirror in enumerate(order, 1)}
    sources = {archive.source for archive in archives if archive.source.startswith(MIRROR_FILE)}
    for path in sorted(source[len(MIRROR_FILE) :] for source in sources):
        old = Path(path).read_text(encoding="utf-8").splitlines()
        new: list[str] = []
        for line in old:
            words = line.split()
            mirror = words[0].rstrip("/") if words else ""
            if mirror in rank:
                kept = [word for word in words[1:] if not word.startswith("priority:")]
                line = "\t".join([words[0], f"priority:{rank[mirror]}", *kept])
            new.append(line)
        if new == old:
            continue
        print(f"Giving the mirrors in {path} the order {', '.join(order)} for the refresh.")
        with tempfile.TemporaryDirectory(prefix="apt-mirrors-") as folder:
            staged = Path(folder) / "mirrors.txt"
            staged.write_text("\n".join(new) + "\n", encoding="utf-8")
            copied = system.run(["cp", str(staged), path], QUERY_SECONDS)
        if not copied.ok:
            print(f"::warning::{describe(f'Writing {path}', copied, QUERY_SECONDS)}.")


def download(
    packages: Sequence[str], cache: Path, system: System, limits: Limits, status: Path | None
) -> list[Path]:
    """Download the archives that the packages need into the cache, and return them."""
    if not clear(cache):
        return []
    spent = 0.0
    order: list[str] = []
    try:
        for attempt in (1, 2):
            archives = plan(packages, system, status)
            if not archives:
                return []
            outcome, spent = fetch_all(archives, cache, system, limits.download, spent, order)
            if outcome == "done":
                # A refresh can change versions, so keep only the archives of the last plan.
                names = {archive.name for archive in archives}
                for path in cache.glob("*.deb"):
                    if path.name not in names:
                        path.unlink()
                (cache / MANIFEST).write_text(" ".join(packages) + "\n", encoding="utf-8")
                return sorted(cache / name for name in names)
            if outcome == "failed" or attempt == 2:
                return []
            # Every mirror refused an archive, so the image's lists can name a version that the mirrors have removed.
            # A failed list from another source does not stop the refresh: the next plan shows whether it helped.
            print("::warning::Refreshing the package lists, then planning the download again.")
            prefer(archives, order, system)
            update = system.run(["apt-get", "update", *APT_NETWORK], limits.network)
            if update.timed_out:
                print(
                    f"::error::{describe('Refreshing the package lists', update, limits.network)}."
                )
                return []
        return []
    finally:
        shutil.rmtree(cache / PARTIAL, ignore_errors=True)


def install(packages: Sequence[str], cache: Path, system: System, limits: Limits) -> int:
    names = " ".join(packages)
    if all_installed(packages, system):
        print(f"{names} already installed.")
        return 0
    with tempfile.TemporaryDirectory(prefix="apt-status-") as folder:
        status = Path(folder) / "status"
        if DPKG_STATUS.is_file():
            shutil.copyfile(DPKG_STATUS, status)
        return install_with(packages, cache, system, limits, status if status.is_file() else None)


def install_with(
    packages: Sequence[str], cache: Path, system: System, limits: Limits, status: Path | None
) -> int:
    names = " ".join(packages)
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
    downloaded = download(packages, cache, system, limits, status)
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
        help="Wall-clock limit for the package list refresh.",
    )
    parser.add_argument(
        "--download-seconds",
        type=seconds,
        default=Limits.download,
        help="Wall-clock limit for all archive downloads of the run together.",
    )
    parser.add_argument("packages", nargs="+")
    args = parser.parse_args(argv)
    limits = Limits(
        install=args.install_seconds, network=args.network_seconds, download=args.download_seconds
    )
    packages: list[str] = args.packages
    cache: Path = args.cache
    return install(packages, cache.expanduser().resolve(), Host(), limits)


if __name__ == "__main__":
    sys.exit(main())
