"""Install apt packages for CI from cached archives, and bound every network step in time (#242).

apt's own timeout ends a silent connection but not a slow one: a mirror that trickles bytes held one CI run until
its job limit. So a run first installs the archives that an earlier run cached, with no network. Only a cache miss
downloads, and each network step then has a wall-clock limit.
"""

from __future__ import annotations

import argparse
import os
import shutil
import subprocess
import sys
import time
from collections.abc import Callable, Sequence
from dataclasses import dataclass
from pathlib import Path

MANIFEST = "packages.txt"
TIMED_OUT = (124, 137)
# A silent mirror fails over in 15 s, and a failed index fails the refresh instead of being ignored.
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
# --fix-broken lets a download repair what a failed cached install left half configured.
APT_INSTALL = ("apt-get", "install", "--yes", "--no-install-recommends", "--fix-broken")


@dataclass(frozen=True)
class Result:
    """How one bounded command ended."""

    returncode: int
    seconds: float
    output: str = ""

    @property
    def ok(self) -> bool:
        return self.returncode == 0

    @property
    def timed_out(self) -> bool:
        return self.returncode in TIMED_OUT


Runner = Callable[[Sequence[str], float], Result]


def bounded(command: Sequence[str], limit: float, *, root: bool) -> list[str]:
    """The command line that runs `command` as root, killed after `limit` seconds."""
    prefix = [] if root else ["sudo"]
    return [*prefix, "timeout", "--kill-after=10", f"{limit:g}", *command]


def run_bounded(command: Sequence[str], limit: float) -> Result:
    """Run a bounded command, and echo its output as it arrives so a slow step shows where it is."""
    start = time.monotonic()
    lines: list[str] = []
    with subprocess.Popen(  # noqa: S603 - fixed apt and dpkg commands built by this script.
        bounded(command, limit, root=os.geteuid() == 0),
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
    ) as process:
        assert process.stdout is not None  # noqa: S101 - stdout=PIPE always opens it.
        for line in process.stdout:
            sys.stdout.write(line)
            sys.stdout.flush()
            lines.append(line)
    return Result(process.returncode, time.monotonic() - start, "".join(lines))


def all_installed(packages: Sequence[str], run: Runner, limit: float) -> bool:
    result = run(["dpkg-query", "--show", "--showformat=${db:Status-Status}\\n", *packages], limit)
    states = result.output.split()
    return (
        result.ok and len(states) == len(packages) and all(state == "installed" for state in states)
    )


def describe(step: str, result: Result, limit: float) -> str:
    if result.timed_out:
        return f"{step} stopped at its {limit:g} s limit"
    return f"{step} failed with exit code {result.returncode} after {result.seconds:.0f} s"


def from_cache(packages: Sequence[str], cache: Path, run: Runner, limit: float) -> bool:
    archives = sorted(cache.glob("*.deb"))
    manifest = cache / MANIFEST
    if not archives or not manifest.is_file():
        print(f"No cached archives in {cache}; downloading.")
        return False
    if manifest.read_text(encoding="utf-8").split() != list(packages):
        print(f"The cache in {cache} holds other packages; downloading.")
        return False
    result = run(["dpkg", "--install", *(str(archive) for archive in archives)], limit)
    if result.ok and all_installed(packages, run, limit):
        print(
            f"Installed {' '.join(packages)} from {len(archives)} cached archives in {result.seconds:.0f} s, with no network."
        )
        return True
    print(
        f"::warning::{describe('Installing the cached archives', result, limit)}; downloading instead."
    )
    return False


def download(packages: Sequence[str], run: Runner, limit: float) -> bool:
    fetch = [*APT_INSTALL, "--download-only", *APT_NETWORK, *packages]
    first = run(fetch, limit)
    if first.ok:
        return True
    # The image's package lists can name versions that the mirror has since removed, so refresh them and retry once.
    print(
        f"::warning::{describe('Downloading with the image package lists', first, limit)}; refreshing the lists."
    )
    update = run(["apt-get", "update", "--error-on=any", *APT_NETWORK], limit)
    if not update.ok:
        print(f"::error::{describe('Refreshing the package lists', update, limit)}.")
        return False
    second = run(fetch, limit)
    if not second.ok:
        print(f"::error::{describe('Downloading with refreshed package lists', second, limit)}.")
    return second.ok


def save(packages: Sequence[str], downloaded: Sequence[Path], cache: Path) -> None:
    cache.mkdir(parents=True, exist_ok=True)
    for stale in cache.glob("*.deb"):
        stale.unlink()
    for archive in downloaded:
        shutil.copy2(archive, cache / archive.name)
    (cache / MANIFEST).write_text(" ".join(packages) + "\n", encoding="utf-8")


def from_network(
    packages: Sequence[str], cache: Path, archives: Path, run: Runner, limit: float
) -> bool:
    before = set(archives.glob("*.deb"))
    if not download(packages, run, limit):
        return False
    # Copy before installing: some images delete downloaded archives once dpkg has run.
    downloaded = sorted(set(archives.glob("*.deb")) - before)
    save(packages, downloaded, cache)
    result = run([*APT_INSTALL, "--no-download", *packages], limit)
    if not result.ok or not all_installed(packages, run, limit):
        print(f"::error::{describe('Installing the downloaded archives', result, limit)}.")
        return False
    print(
        f"Installed {' '.join(packages)} from {len(downloaded)} downloaded archives, and cached them in {cache}."
    )
    return True


def install(packages: Sequence[str], cache: Path, archives: Path, run: Runner, limit: float) -> int:
    if all_installed(packages, run, limit):
        print(f"{' '.join(packages)} already installed.")
        return 0
    if from_cache(packages, cache, run, limit) or from_network(
        packages, cache, archives, run, limit
    ):
        return 0
    print(
        f"::error::Could not install {' '.join(packages)}: each network step has a {limit:g} s limit (#242)."
    )
    return 1


def main(argv: Sequence[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--cache", type=Path, required=True, help="Directory that holds the cached archives."
    )
    parser.add_argument("--archives", type=Path, default=Path("/var/cache/apt/archives"))
    parser.add_argument(
        "--step-seconds",
        type=float,
        default=75.0,
        help="Wall-clock limit for each apt or dpkg step.",
    )
    parser.add_argument("packages", nargs="+")
    args = parser.parse_args(argv)
    cache: Path = args.cache
    archives: Path = args.archives
    limit: float = args.step_seconds
    packages: list[str] = args.packages
    return install(packages, cache.expanduser().resolve(), archives, run_bounded, limit)


if __name__ == "__main__":
    sys.exit(main())
