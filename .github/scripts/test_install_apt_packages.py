"""Test the cache-first, time-bounded apt installer that CI uses for the DSP instruction profiler (#242)."""

from __future__ import annotations

import contextlib
import hashlib
import http.server
import io
import math
import os
import re
import shutil
import subprocess
import sys
import tempfile
import threading
import time
import unittest
from dataclasses import dataclass, replace
from pathlib import Path
from typing import TYPE_CHECKING, ClassVar
from unittest import mock
from urllib.parse import quote, unquote

import install_apt_packages as apt
from install_apt_packages import Archive, Limits, Result

if TYPE_CHECKING:
    from collections.abc import Sequence

PACKAGES = ("mono-runtime", "valgrind")
LIMITS = Limits(install=60.0, network=120.0, download=300.0)
WORKFLOW = Path(__file__).resolve().parents[1] / "workflows" / "ci.yml"
# The profiler's archives on ubuntu-24.04, from run 47280805717.
PROFILER_BYTES = 29.5e6
# The runner's own architecture: apt shows its record, or an `all` record, for a name with no architecture.
NATIVE = "amd64"
FIRST = "http://first.example/ubuntu"
SECOND = "https://second.example/ubuntu"
THIRD = "https://third.example/ubuntu"
# The fake system marks a download with no speed limit with this word.
ANY_SPEED = "any-speed"


def everywhere(behaviour: str) -> dict[str, str]:
    """The same behaviour for every mirror."""
    return dict.fromkeys((FIRST, SECOND, THIRD), behaviour)


# The runner's mirror file, out of order: apt and this installer sort it by priority.
MIRROR_FILE = f"{SECOND}/\tpriority:2\n# a comment\n\n{FIRST}/\tpriority:1\nftp://old.example/\n{THIRD}/\tpriority:3\n"


@dataclass(frozen=True)
class FakeArchive:
    package: str
    version: str
    architecture: str
    section: str
    content: bytes
    stale: bool = False

    @property
    def name(self) -> str:
        """The name apt gives the archive in its cache: the epoch's colon is escaped."""
        return f"{self.package}_{self.version.replace(':', '%3a')}_{self.architecture}.deb"

    @property
    def pool(self) -> str:
        """The archive's path in the pool, which has no epoch."""
        version = self.version.split(":", 1)[-1]
        letter = self.package[0]
        return f"pool/{self.section}/{letter}/{self.package}/{self.package}_{version}_{self.architecture}.deb"

    def uri_line(self, mirror_file: Path) -> str:
        md5 = hashlib.md5(self.content).hexdigest()  # noqa: S324 - apt prints MD5 here; the installer ignores it.
        uri = f"mirror+file:{mirror_file}/{quote(self.pool, safe='/')}"
        return f"'{uri}' {self.name} {len(self.content)} MD5Sum:{md5}"

    def record(self) -> str:
        return "\n".join(
            [
                f"Package: {self.package}",
                f"Version: {self.version}",
                f"Architecture: {self.architecture}",
                "Description: test record",
                " A continuation line: it has a colon.",
                f"Filename: {self.pool}",
                f"Size: {len(self.content)}",
                f"MD5sum: {hashlib.md5(self.content).hexdigest()}",  # noqa: S324 - a record field.
                f"SHA256: {hashlib.sha256(self.content).hexdigest()}",
            ]
        )


MONO = FakeArchive(
    "mono-runtime", "6.8.0.105+dfsg-3.6ubuntu2", "amd64", "universe", b"mono archive"
)
VALGRIND = FakeArchive("valgrind", "1:3.22.0-0ubuntu3", "amd64", "main", b"valgrind archive")
# One version of a multiarch library for two architectures: the same pool folder, other files.
LIBC = FakeArchive("libc6", "2.39-0ubuntu8", "amd64", "main", b"libc6 amd64 archive")
LIBC_I386 = replace(LIBC, architecture="i386", content=b"libc6 i386 archive")


def option(command: Sequence[str], name: str) -> str:
    """The value of an apt `-o name=value` option on a command line."""
    values = [word.split("=", 1)[1] for word in command if word.startswith(f"{name}=")]
    assert len(values) == 1, f"{name} in {command}"
    return values[0]


def shows_no_source(command: Sequence[str]) -> bool:
    """True when the command points apt at an empty source list, an empty source folder, and no package lists."""
    sources = Path(option(command, "Dir::Etc::SourceList"))
    parts = Path(option(command, "Dir::Etc::SourceParts"))
    lists = Path(option(command, "Dir::State::Lists"))
    return (
        sources.read_text(encoding="utf-8") == ""
        and not any(parts.iterdir())
        and not any(path.is_file() for path in lists.rglob("*"))
        and option(command, "Dir::Cache::pkgcache") == ""
        and option(command, "Dir::Cache::srcpkgcache") == ""
    )


class FakeSystem:
    """Plays apt, dpkg and the mirrors against a cache folder, and records each step.

    A mirror, or a package on every mirror, behaves as `ok`, `slow`, `crawl`, `corrupt`, `short`, `down`, `stall` or
    `refused`. A slow mirror finishes in 60 s when a download has no speed limit. A stale archive is refused by every
    mirror until the package lists are refreshed. `clock` adds up the
    seconds that each step reports, and a query counts as its whole limit. A command that works ends by its limit;
    only one that a timeout stops can run on into its kill grace.
    """

    def __init__(
        self,
        mirror_file: Path,
        exits: dict[str, list[int]] | None = None,
        *,
        mirrors: dict[str, str] | None = None,
        archives: Sequence[FakeArchive] = (MONO, VALGRIND),
        after_refresh: Sequence[FakeArchive] | None = None,
        installed: bool = False,
        install_works: bool = True,
        plan_works: bool = True,
        missing_until_refresh: bool = False,
        records_work: bool = True,
        durations: dict[str, float] | None = None,
        status: Path | None = None,
    ) -> None:
        self.mirror_file = mirror_file
        self.exits = exits or {}
        self.mirrors = mirrors or {}
        self.archives = list(archives)
        self.after_refresh = list(after_refresh) if after_refresh is not None else None
        self.installed = installed
        self.install_works = install_works
        self.plan_works = plan_works
        self.missing_until_refresh = missing_until_refresh
        self.records_work = records_work
        self.durations = durations or {}
        self.status = status
        self.refreshed = False
        self.clock = 0.0
        self.planned_status: list[str] = []
        self.events: list[tuple[str, list[str], float]] = []
        self.offline: list[bool] = []

    def current(self) -> list[FakeArchive]:
        return (
            self.after_refresh
            if self.refreshed and self.after_refresh is not None
            else self.archives
        )

    def code(self, step: str) -> int:
        planned = self.exits.get(step, [])
        return planned.pop(0) if planned else 0

    def run(self, command: Sequence[str], limit: float) -> Result:
        steps = {"apt-get update": "update", "cp": "prefer"}
        step = steps.get(" ".join(command[:2]), steps.get(command[0], "install"))
        self.events.append((step, list(command), limit))
        code = self.code(step)
        if step == "update":
            self.refreshed = True
        elif step == "prefer":
            shutil.copyfile(command[1], command[2])
        else:
            self.offline.append(shows_no_source(command))
            if self.status is not None:
                self.status.write_text("changed by an install", encoding="utf-8")
            if code == 0 and self.install_works:
                self.installed = True
        seconds = self.durations.get(step, 1.0)
        self.clock += seconds
        return Result(code, seconds)

    def output(self, command: Sequence[str]) -> str | None:
        self.clock += apt.QUERY_SECONDS
        if command[0] == "dpkg-query":
            state = "installed" if self.installed else "not-installed"
            return "".join(f"{state}\n" for _ in command[3:])
        if "--print-uris" in command:
            self.events.append(("plan", list(command), 0.0))
            status = [
                word.split("=", 1)[1] for word in command if word.startswith("Dir::State::status=")
            ]
            self.planned_status += [Path(path).read_text(encoding="utf-8") for path in status]
            # apt cannot plan a package that the image's lists do not name.
            if not self.plan_works or (self.missing_until_refresh and not self.refreshed):
                return None
            return "".join(f"{archive.uri_line(self.mirror_file)}\n" for archive in self.current())
        assert list(command[:2]) == ["apt-cache", "show"], command
        self.events.append(("records", list(command), 0.0))
        wanted = set(command[2:])
        shown = [
            a.record()
            for a in self.current()
            if f"{a.package}:{a.architecture}={a.version}" in wanted
            or (a.architecture in ("all", NATIVE) and f"{a.package}={a.version}" in wanted)
        ]
        if not self.records_work:
            shown = [re.sub(r"\nSHA256: .*", "", record) for record in shown]
        return "\n\n".join(shown) + "\n"

    def fetch(self, url: str, target: Path, limit: float, *, any_speed: bool = False) -> Result:
        self.events.append(
            ("fetch", [url, str(target), *([ANY_SPEED] if any_speed else [])], limit)
        )
        mirror, _, pool = url.partition("/pool/")
        archive = next(a for a in self.current() if a.pool == unquote(f"pool/{pool}"))
        by_mirror = self.mirrors.get(mirror, "ok")
        by_package = self.mirrors.get(archive.package, by_mirror)
        behaviour = "refused" if archive.stale and not self.refreshed else by_package
        if any_speed and behaviour in ("slow", "sluggish"):
            behaviour = "patient" if behaviour == "slow" else "stall"
        results = {
            "ok": (0, archive.content, 1.0),
            # A transfer that ends as its limit ends: the longest that a download that works can take.
            "crawl": (0, archive.content, limit),
            "corrupt": (0, archive.content.upper(), 1.0),
            "short": (0, archive.content[:3], 1.0),
            "slow": (apt.CURL_TOO_SLOW, b"some", 15.0),
            "slower": (apt.CURL_TOO_SLOW, b"so", 15.0),
            # Like a slow mirror, but with no speed limit it stalls.
            "sluggish": (apt.CURL_TOO_SLOW, b"some", 15.0),
            # curl also exits with 28 when a mirror does not connect in time, and then it has written nothing.
            "silent": (apt.CURL_TOO_SLOW, None, apt.CONNECT_SECONDS),
            # A slow mirror with no speed limit finishes.
            "patient": (0, archive.content, 60.0),
            "refused": (apt.CURL_HTTP_ERROR, None, 0.5),
            "down": (7, None, 10.0),
            # curl ends a slow transfer itself, so only a curl that hangs meets the outer timeout, at its limit.
            "stall": (124, b"some", limit),
        }
        code, content, seconds = results[behaviour]
        if content is not None:
            target.write_bytes(content)
        self.clock += seconds
        return Result(code, seconds)

    def steps(self) -> list[str]:
        return [step for step, _, _ in self.events if step != "records"]

    def command(self, step: str, index: int = 0) -> list[str]:
        return [command for kind, command, _ in self.events if kind == step][index]

    def fetched(self) -> list[tuple[str, str]]:
        """The mirror and archive file of each download, in order."""
        found: list[tuple[str, str]] = []
        for kind, command, _ in self.events:
            if kind == "fetch":
                mirror, _, pool = command[0].partition("/pool/")
                found.append((mirror, unquote(pool).rsplit("/", 1)[1]))
        return found

    def any_speed(self) -> list[bool]:
        """Whether each download had no speed limit, in order."""
        return [ANY_SPEED in command for kind, command, _ in self.events if kind == "fetch"]

    def limits(self, step: str) -> list[float]:
        return [limit for kind, _, limit in self.events if kind == step]


class InstallTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.folder = Path(directory.name)
        self.cache = self.folder / "cache"
        self.mirror_file = self.folder / "apt-mirrors.txt"
        self.mirror_file.write_text(MIRROR_FILE, encoding="utf-8")
        self.status = self.folder / "status"
        self.status.write_text("before any install", encoding="utf-8")
        patch = mock.patch.object(apt, "DPKG_STATUS", self.status)
        patch.start()
        self.addCleanup(patch.stop)

    def install(self, system: FakeSystem, limits: Limits = LIMITS) -> tuple[int, str]:
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = apt.install(PACKAGES, self.cache, system, limits)
        return code, output.getvalue()

    def fill_cache(
        self,
        packages: str = "mono-runtime valgrind",
        archives: Sequence[FakeArchive] = (MONO, VALGRIND),
    ) -> list[Path]:
        """A cache that an earlier run saved, with the archives that the plan names."""
        self.cache.mkdir()
        for archive in archives:
            (self.cache / archive.name).write_bytes(archive.content)
        (self.cache / apt.MANIFEST).write_text(f"{packages}\n", encoding="utf-8")
        return sorted(self.cache / archive.name for archive in archives)

    def cache_files(self) -> list[str]:
        return sorted(path.name for path in self.cache.iterdir())

    def assert_downloaded(self, *archives: FakeArchive) -> None:
        assert self.cache_files() == sorted([*(a.name for a in archives), apt.MANIFEST])
        for archive in archives:
            assert (self.cache / archive.name).read_bytes() == archive.content

    def test_installed_packages_need_no_step(self) -> None:
        system = FakeSystem(self.mirror_file, installed=True)
        code, _ = self.install(system)
        assert (code, system.steps()) == (0, [])

    def test_a_cache_hit_installs_the_archive_files_with_apt_and_no_source(self) -> None:
        cached = self.fill_cache()
        (self.cache / "old_1_all.deb").write_bytes(b"deb")
        system = FakeSystem(self.mirror_file)
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["plan", "install"])
        command = system.command("install")
        # One `dpkg --install` cannot install mono-gac, which pre-depends on mono-runtime-common.
        assert command[: len(apt.APT_INSTALL)] == list(apt.APT_INSTALL)
        # Only the archives that the plan names: the image's lists, not the cache, choose the versions.
        assert command[-2:] == [str(path) for path in cached]
        assert str(self.cache / "old_1_all.deb") not in command
        assert system.offline == [True]
        assert "with no network" in output

    def test_a_cache_of_other_packages_is_replaced(self) -> None:
        self.fill_cache(
            "mono-runtime", [replace(MONO, version="1"), replace(VALGRIND, version="2")]
        )
        system = FakeSystem(self.mirror_file)
        code, _ = self.install(system)
        assert (code, system.steps()) == (0, ["plan", "fetch", "fetch", "install"])
        self.assert_downloaded(MONO, VALGRIND)

    def test_a_failed_cached_install_installs_again(self) -> None:
        # The archives match apt's lists, so a download would give the same files. --fix-broken can repair the state.
        self.fill_cache()
        system = FakeSystem(self.mirror_file, {"install": [100]})
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["plan", "install", "install"])
        assert "::warning::Installing the cached archives failed with exit code 100" in output
        assert "Downloading 0 of 2 archives" in output

    def test_a_cached_install_that_stalls_stops(self) -> None:
        self.fill_cache()
        system = FakeSystem(self.mirror_file, {"install": [124]})
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan", "install"])
        assert "::error::Installing the cached archives stopped at its 60 s limit" in output

    def test_an_install_that_leaves_a_package_out_fails(self) -> None:
        system = FakeSystem(self.mirror_file, install_works=False)
        code, output = self.install(system)
        assert code == 1
        assert (
            "Installing the downloaded archives ended, but left a package not installed" in output
        )

    def test_a_miss_asks_apt_for_the_archives_and_downloads_each_once(self) -> None:
        system = FakeSystem(self.mirror_file)
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["plan", "fetch", "fetch", "install"])
        plan = system.command("plan")
        assert "--print-uris" in plan
        assert plan[-2:] == list(PACKAGES)
        # apt plans into an empty folder of its own, so it names every archive that the cache does not hold.
        assert option(plan, "Dir::Cache::Archives") != f"{self.cache}/"
        assert option(plan, "Debug::NoLocking") == "1"
        records = system.command("records")
        assert records[2:] == [
            "mono-runtime:amd64=6.8.0.105+dfsg-3.6ubuntu2",
            "valgrind:amd64=1:3.22.0-0ubuntu3",
        ]
        # The first mirror by priority, though the mirror file lists it second.
        assert system.fetched() == [
            (FIRST, "mono-runtime_6.8.0.105+dfsg-3.6ubuntu2_amd64.deb"),
            (FIRST, "valgrind_3.22.0-0ubuntu3_amd64.deb"),
        ]
        assert Path(system.command("fetch")[1]).parent == self.cache / apt.PARTIAL
        assert system.command("install")[-2:] == [
            str(self.cache / a.name) for a in (MONO, VALGRIND)
        ]
        assert system.offline == [True]
        self.assert_downloaded(MONO, VALGRIND)
        manifest = (self.cache / apt.MANIFEST).read_text(encoding="utf-8")
        assert manifest == "mono-runtime valgrind\n"
        assert f"Downloading 2 of 2 archives (0.0 MB) from {FIRST}, {SECOND}, {THIRD}." in output
        assert "from 2 downloaded archives, and cached them" in output

    def test_a_slow_mirror_is_left_for_the_next_one(self) -> None:
        # The case apt cannot handle: the mirror answers, but too slowly to finish (#242).
        system = FakeSystem(self.mirror_file, mirrors={FIRST: "slow"})
        code, output = self.install(system)
        assert code == 0
        # Once a mirror fails, the next archives go to the others first.
        assert [mirror for mirror, _ in system.fetched()] == [FIRST, SECOND, SECOND]
        assert f"from {FIRST}: too slow, or past its time limit; trying the next mirror." in output
        self.assert_downloaded(MONO, VALGRIND)

    def test_a_refresh_starts_with_the_mirror_that_delivered(self) -> None:
        # A mirror that refuses an archive stays where it is, so the mirror that delivered must move ahead of it.
        stale = replace(VALGRIND, stale=True)
        system = FakeSystem(self.mirror_file, mirrors={FIRST: "refused"}, archives=(MONO, stale))
        code, _ = self.install(system)
        assert code == 0
        assert f"{SECOND}/\tpriority:1\n" in self.mirror_file.read_text(encoding="utf-8")
        assert system.fetched()[-1] == (SECOND, "valgrind_3.22.0-0ubuntu3_amd64.deb")

    def test_a_refresh_starts_with_the_mirror_that_worked(self) -> None:
        # apt's refresh does not leave a slow mirror either, so it gets the order that this run learned.
        stale = replace(VALGRIND, stale=True)
        system = FakeSystem(self.mirror_file, mirrors={FIRST: "slow"}, archives=(MONO, stale))
        code, _ = self.install(system)
        assert code == 0
        assert system.steps()[5:9] == ["fetch", "prefer", "update", "plan"]
        mirrors = self.mirror_file.read_text(encoding="utf-8")
        assert f"{SECOND}/\tpriority:1\n" in mirrors
        assert f"{THIRD}/\tpriority:2\n" in mirrors
        assert f"{FIRST}/\tpriority:3\n" in mirrors
        assert "# a comment\n\n" in mirrors, "other lines stay as they were"
        # The second round keeps the order, so it does not try the slow mirror first again.
        assert system.fetched()[-1] == (SECOND, "valgrind_3.22.0-0ubuntu3_amd64.deb")

    def test_the_plan_reads_the_status_from_before_any_install(self) -> None:
        # A cached install that failed after it installed some packages must not shrink the plan, and then the cache.
        self.fill_cache()
        system = FakeSystem(self.mirror_file, {"install": [100]}, status=self.status)
        code, _ = self.install(system)
        assert code == 0
        assert system.planned_status == ["before any install"]

    def test_restored_archives_that_match_the_lists_are_kept(self) -> None:
        self.fill_cache(archives=[MONO, replace(VALGRIND, version="1:3.21.0-0ubuntu1")])
        system = FakeSystem(self.mirror_file)
        code, output = self.install(system)
        assert code == 0
        assert system.fetched() == [(FIRST, "valgrind_3.22.0-0ubuntu3_amd64.deb")]
        assert "Downloading 1 of 2 archives" in output
        self.assert_downloaded(MONO, VALGRIND)

    def test_a_cache_from_an_older_image_is_not_installed(self) -> None:
        # The cache key's prefix restores the last image's archives. They must match this image's lists to install.
        cases = {
            "an older version": [
                replace(MONO, version="6.8.0.105+dfsg-3.6ubuntu1"),
                VALGRIND,
            ],
            "other bytes": [replace(MONO, content=b"mono archivf"), VALGRIND],
            "an archive missing": [VALGRIND],
        }
        for case, archives in cases.items():
            with self.subTest(case):
                shutil.rmtree(self.cache, ignore_errors=True)
                self.fill_cache(archives=archives)
                system = FakeSystem(self.mirror_file)
                code, output = self.install(system)
                assert (code, system.steps()) == (0, ["plan", "fetch", "install"])
                assert (
                    f"has no archive that matches apt's lists for {MONO.name}; downloading."
                    in output
                )
                assert system.command("install")[-2:] == [
                    str(self.cache / a.name) for a in (MONO, VALGRIND)
                ]
                self.assert_downloaded(MONO, VALGRIND)

    def test_a_cached_install_that_leaves_a_package_out_installs_again(self) -> None:
        self.fill_cache()
        system = FakeSystem(self.mirror_file, install_works=False)
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan", "install", "install"])
        assert (
            "::warning::Installing the cached archives ended, but left a package not installed; downloading"
            in output
        )

    def test_a_download_that_does_not_match_apts_lists_goes_to_the_next_mirror(
        self,
    ) -> None:
        cases = {
            "corrupt": "its SHA-256 does not match apt's lists",
            "short": "3 bytes, but apt's lists give 12",
            "down": "curl failed with exit code 7",
        }
        for behaviour, message in cases.items():
            with self.subTest(behaviour):
                shutil.rmtree(self.cache, ignore_errors=True)
                system = FakeSystem(self.mirror_file, mirrors={FIRST: behaviour})
                code, output = self.install(system)
                assert code == 0
                assert [mirror for mirror, _ in system.fetched()] == [FIRST, SECOND, SECOND]
                assert message in output
                self.assert_downloaded(MONO, VALGRIND)

    def test_mirrors_that_all_fail_stop_without_a_refresh(self) -> None:
        system = FakeSystem(
            self.mirror_file, mirrors={FIRST: "down", SECOND: "silent", THIRD: "corrupt"}
        )
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan", "fetch", "fetch", "fetch"])
        assert f"::error::No mirror gave {MONO.name}." in output
        assert "::error::Could not download the archives for mono-runtime valgrind" in output
        assert self.cache_files() == [], "no partial or unchecked archive may stay in the cache"

    def test_mirrors_that_are_all_slow_give_one_more_try_at_any_speed(self) -> None:
        # Mirrors that all send below MIN_RATE, which curl leaves on a large archive, though the budget could take it (#247).
        system = FakeSystem(self.mirror_file, mirrors=everywhere("slow"))
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["plan", *["fetch"] * 8, "install"])
        tries = [FIRST, SECOND, THIRD, FIRST]
        files = [archive.pool.rsplit("/", 1)[1] for archive in (MONO, VALGRIND)]
        assert system.fetched() == [(mirror, file) for file in files for mirror in tries]
        assert system.any_speed() == [False, False, False, True] * 2
        # The try at any speed gets only what is left of the budget: 45 s went to the slow tries before it.
        assert system.limits("fetch") == [300.0, 285.0, 270.0, 255.0, 195.0, 180.0, 165.0, 150.0]
        assert (
            f"::warning::No mirror gave {MONO.name}; trying {FIRST}, which sent the most before it was left"
            in output
        )
        self.assert_downloaded(MONO, VALGRIND)

    def test_the_try_at_any_speed_goes_to_the_mirror_that_sent_the_most(self) -> None:
        system = FakeSystem(
            self.mirror_file, mirrors={FIRST: "silent", SECOND: "slower", THIRD: "slow"}
        )
        code, _ = self.install(system)
        assert code == 0
        assert [mirror for mirror, _ in system.fetched()] == [
            *[FIRST, SECOND, THIRD, THIRD],
            *[THIRD, FIRST, SECOND, THIRD],
        ]
        assert system.any_speed() == [False, False, False, True] * 2
        self.assert_downloaded(MONO, VALGRIND)

    def test_a_try_at_any_speed_that_fails_is_the_last_try(self) -> None:
        system = FakeSystem(self.mirror_file, mirrors=everywhere("sluggish"))
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan", *["fetch"] * 4])
        assert system.any_speed() == [False, False, False, True]
        assert f"from {FIRST}: stopped at its 255 s limit." in output
        assert f"::error::No mirror gave {MONO.name}." in output

    def test_mirrors_that_send_nothing_get_no_try_at_any_speed(self) -> None:
        system = FakeSystem(self.mirror_file, mirrors=everywhere("silent"))
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan", "fetch", "fetch", "fetch"])
        assert not any(system.any_speed())
        assert f"::error::No mirror gave {MONO.name}." in output

    def test_a_mirror_that_fails_for_another_reason_leaves_the_try_to_a_slow_one(self) -> None:
        for behaviour in ("down", "refused", "corrupt"):
            with self.subTest(behaviour):
                shutil.rmtree(self.cache, ignore_errors=True)
                system = FakeSystem(
                    self.mirror_file, mirrors={FIRST: behaviour, SECOND: "slow", THIRD: "slow"}
                )
                code, _ = self.install(system)
                assert code == 0
                tried = zip(system.fetched(), system.any_speed(), strict=True)
                assert [mirror for (mirror, _), fast in tried if fast] == [SECOND, SECOND]
                self.assert_downloaded(MONO, VALGRIND)

    def test_archives_that_every_mirror_refuses_refresh_the_lists_once(self) -> None:
        stale = replace(VALGRIND, stale=True)
        system = FakeSystem(self.mirror_file, archives=(MONO, stale))
        code, output = self.install(system)
        assert code == 0
        assert system.steps() == [
            *["plan", "fetch", "fetch", "fetch", "fetch", "update"],
            *["plan", "fetch", "install"],
        ]
        assert "Refreshing the package lists, then planning the download again." in output
        self.assert_downloaded(MONO, stale)

    def test_a_refresh_that_changes_versions_keeps_only_the_new_plan(self) -> None:
        old = replace(MONO, version="6.8.0.105+dfsg-3.6ubuntu1")
        stale = replace(VALGRIND, stale=True)
        system = FakeSystem(self.mirror_file, archives=(old, stale), after_refresh=(MONO, VALGRIND))
        code, _ = self.install(system)
        assert code == 0
        self.assert_downloaded(MONO, VALGRIND)

    def test_archives_still_refused_after_a_refresh_stop(self) -> None:
        system = FakeSystem(self.mirror_file, mirrors=everywhere("refused"))
        code, output = self.install(system)
        assert code == 1
        assert system.steps() == ["plan", *["fetch"] * 3, "update", "plan", *["fetch"] * 3]
        assert output.count(f"::error::No mirror gave {MONO.name}.") == 2

    def test_a_failed_refresh_still_plans_again(self) -> None:
        # Another source, such as packages.microsoft.com, can fail the refresh without harm to these packages.
        stale = replace(VALGRIND, stale=True)
        system = FakeSystem(self.mirror_file, {"update": [100]}, archives=(MONO, stale))
        code, _ = self.install(system)
        assert code == 0
        assert system.steps()[-3:] == ["plan", "fetch", "install"]

    def test_a_refresh_that_stalls_stops(self) -> None:
        stale = replace(VALGRIND, stale=True)
        system = FakeSystem(self.mirror_file, {"update": [124]}, archives=(MONO, stale))
        code, output = self.install(system)
        assert (code, system.steps()[-1]) == (1, "update")
        assert "::error::Refreshing the package lists stopped at its 120 s limit." in output

    def test_the_downloads_share_one_budget(self) -> None:
        system = FakeSystem(self.mirror_file, mirrors=everywhere("slow"))
        code, output = self.install(system, Limits(install=60.0, network=120.0, download=20.0))
        assert code == 1
        # Each download gets what is left of the budget: 20 s, then 5 s after a slow one used 15 s.
        assert system.limits("fetch") == [20.0, 5.0]
        assert "::error::The downloads used their 20 s budget." in output

    def test_a_download_that_stalls_uses_the_rest_of_the_budget(self) -> None:
        system = FakeSystem(self.mirror_file, mirrors={FIRST: "stall"})
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan", "fetch"])
        assert f"from {FIRST}: stopped at its 300 s limit" in output
        assert "::error::The downloads used their 300 s budget." in output

    def test_a_plan_that_fails_refreshes_the_lists_once(self) -> None:
        system = FakeSystem(self.mirror_file, plan_works=False)
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan", "update", "plan"])
        assert (
            output.count("::warning::apt could not name the archives that the packages need.") == 2
        )
        assert "::error::Could not download the archives for mono-runtime valgrind" in output

    def test_a_package_that_only_new_lists_name_installs(self) -> None:
        system = FakeSystem(self.mirror_file, missing_until_refresh=True)
        code, _ = self.install(system)
        assert (code, system.steps()) == (
            0,
            ["plan", "update", "plan", "fetch", "fetch", "install"],
        )
        self.assert_downloaded(MONO, VALGRIND)

    def test_an_archive_with_no_sha256_is_not_downloaded(self) -> None:
        system = FakeSystem(self.mirror_file, records_work=False)
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan", "update", "plan"])
        assert "with no HTTP mirror or no SHA-256 to check it against" in output

    def test_a_foreign_architecture_gets_its_own_sha256(self) -> None:
        system = FakeSystem(self.mirror_file, archives=(LIBC, LIBC_I386))
        code, _ = self.install(system)
        assert code == 0
        assert system.command("records")[2:] == [
            "libc6:amd64=2.39-0ubuntu8",
            "libc6:i386=2.39-0ubuntu8",
        ]
        self.assert_downloaded(LIBC, LIBC_I386)

    def test_a_folder_that_is_not_a_cache_is_left_alone(self) -> None:
        self.cache.mkdir()
        (self.cache / "notes.txt").write_text("keep", encoding="utf-8")
        (self.cache / "old_1_all.deb").write_bytes(b"deb")
        system = FakeSystem(self.mirror_file)
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["plan"])
        assert "holds notes.txt, so it is not an archive cache" in output
        assert self.cache_files() == ["notes.txt", "old_1_all.deb"]

    def test_archives_left_by_a_failed_run_are_replaced(self) -> None:
        self.cache.mkdir()
        (self.cache / "old_1_all.deb").write_bytes(b"deb")
        (self.cache / apt.PARTIAL).mkdir()
        system = FakeSystem(self.mirror_file)
        code, _ = self.install(system)
        assert code == 0
        self.assert_downloaded(MONO, VALGRIND)

    def test_each_step_has_its_limit(self) -> None:
        self.fill_cache()
        system = FakeSystem(self.mirror_file, {"install": [100]})
        self.install(system)
        assert system.limits("install") == [LIMITS.install, LIMITS.install]
        shutil.rmtree(self.cache)
        stale = replace(VALGRIND, stale=True)
        system = FakeSystem(self.mirror_file, archives=(MONO, stale))
        self.install(system)
        assert system.limits("update") == [LIMITS.network]
        # Each download gets what is left of the run's download budget.
        assert system.limits("fetch") == [300.0, 299.0, 298.5, 298.0, 297.5]

    def test_the_longest_runs_stay_within_the_worst_case(self) -> None:
        # Each step runs to its limit; a mirror file rewrite that a timeout stops runs on into its kill grace and then
        # goes on. Each query counts as its whole limit.
        grace = apt.KILL_GRACE
        # A miss: a slow mirror, every mirror refusing a stale archive, the mirror file rewrite, the refresh, a last
        # download that uses the rest of the budget, and the last install.
        miss = FakeSystem(
            self.mirror_file,
            {"prefer": [124]},
            mirrors={FIRST: "slow", "valgrind": "crawl"},
            archives=(MONO, replace(VALGRIND, stale=True)),
            durations={
                "install": LIMITS.install,
                "update": LIMITS.network,
                "prefer": apt.QUERY_SECONDS + grace,
            },
        )
        code, _ = self.install(miss)
        assert code == 0
        assert miss.steps().count("prefer") == 1
        # Only the cached install, its state query and four kill graces are not in this run.
        unused = LIMITS.install + apt.QUERY_SECONDS + 4 * grace
        assert math.isclose(LIMITS.worst_case() - miss.clock, unused), (
            miss.clock,
            LIMITS.worst_case(),
        )
        # A hit: a cached install that leaves a package out, and a second install. It downloads nothing.
        shutil.rmtree(self.cache)
        self.fill_cache()
        hit = FakeSystem(
            self.mirror_file, install_works=False, durations={"install": LIMITS.install}
        )
        self.install(hit)
        assert hit.steps() == ["plan", "install", "install"]
        assert hit.clock < miss.clock

    def test_the_budget_covers_the_profiler_at_the_lowest_accepted_speed(self) -> None:
        # Two mirrors that are too slow each cost their connect and speed windows once, and then move behind the
        # third, which sends at MIN_RATE. The profiler gets half its size again as margin: a refresh can add archives.
        slow = 2 * (apt.CONNECT_SECONDS + apt.SLOW_SECONDS)
        assert 1.5 * PROFILER_BYTES / apt.MIN_RATE + slow <= Limits().download

    def test_a_limit_that_would_turn_off_timeout_is_refused(self) -> None:
        # The install must not start: a regression here would run the real apt.
        never = mock.patch.object(apt, "install", side_effect=AssertionError("installed"))
        for name in ("--install-seconds", "--network-seconds", "--download-seconds"):
            for value in ("0", "-5", "nan", "inf"):
                code: object = None
                with never, contextlib.redirect_stderr(io.StringIO()):
                    try:
                        apt.main(["--cache", str(self.cache), name, value, "sl"])
                    except SystemExit as stop:
                        code = stop.code
                assert code == 2, (name, value)

    def test_the_refresh_limits_apt_and_tolerates_other_sources(self) -> None:
        stale = replace(VALGRIND, stale=True)
        system = FakeSystem(self.mirror_file, archives=(MONO, stale))
        self.install(system)
        update = system.command("update")
        assert "Acquire::http::Timeout=15" in update
        assert "Acquire::https::Timeout=15" in update
        assert "--error-on=any" not in update


class PlanTests(unittest.TestCase):
    def test_the_mirror_list_follows_priority(self) -> None:
        with tempfile.TemporaryDirectory() as folder:
            path = Path(folder) / "apt-mirrors.txt"
            path.write_text(f"https://none.example/\n{MIRROR_FILE}", encoding="utf-8")
            assert apt.mirror_list(f"mirror+file:{path}") == [
                FIRST,
                SECOND,
                THIRD,
                "https://none.example",
            ]
            output = io.StringIO()
            with contextlib.redirect_stdout(output):
                assert apt.mirror_list(f"mirror+file:{path}.missing") == []
            assert "::warning::Cannot read the mirror list" in output.getvalue()
        assert apt.mirror_list("http://deb.debian.org/debian") == ["http://deb.debian.org/debian"]
        assert apt.mirror_list("cdrom:[Ubuntu]") == []

    def test_the_plan_reads_what_apt_prints(self) -> None:
        # In the format of apt 2.6: `install --print-uris` and `apt-cache show`, for a source behind a mirror file.
        uri = (
            "'mirror+file:/etc/apt/apt-mirrors.txt/pool/main/c/ca-certificates/"
            "ca-certificates_20230311%2bdeb12u1_all.deb' ca-certificates_20230311+deb12u1_all.deb 155260 "
            "MD5Sum:3c1f8ba1b2a0f0b2f3e5d7a1c9b8e7f6\n"
        )
        record = (
            "Package: ca-certificates\nVersion: 20230311+deb12u1\nArchitecture: all\n"
            "Filename: pool/main/c/ca-certificates/ca-certificates_20230311+deb12u1_all.deb\n"
            "Size: 155260\n"
            "SHA256: 0d5f444f594e48c1e16a41d8fc628a09b24c658916a1274025c2330f2a802bed\n\n"
        )
        answers = {"--print-uris": uri, "show": record}
        queries: list[list[str]] = []

        class Apt:
            def run(self, command: Sequence[str], limit: float) -> Result:
                del limit
                raise AssertionError(command)

            def output(self, command: Sequence[str]) -> str | None:
                queries.append(list(command))
                return next(text for key, text in answers.items() if key in command)

            def fetch(
                self, url: str, target: Path, limit: float, *, any_speed: bool = False
            ) -> Result:
                del target, limit, any_speed
                raise AssertionError(url)

        with mock.patch.object(apt, "mirror_list", return_value=[FIRST, SECOND]):
            archives = apt.plan(["ca-certificates"], Apt(), None)
        # An `all` archive keeps its name unqualified.
        assert queries[1] == ["apt-cache", "show", "ca-certificates=20230311+deb12u1"]
        assert archives == [
            Archive(
                name="ca-certificates_20230311+deb12u1_all.deb",
                pool="pool/main/c/ca-certificates/ca-certificates_20230311%2bdeb12u1_all.deb",
                size=155260,
                sha256="0d5f444f594e48c1e16a41d8fc628a09b24c658916a1274025c2330f2a802bed",
                source="mirror+file:/etc/apt/apt-mirrors.txt",
                mirrors=(FIRST, SECOND),
            )
        ]


def core_tests_job() -> tuple[str, list[str]]:
    """The core-tests job's text, and the text of each of its steps."""
    workflow = WORKFLOW.read_text(encoding="utf-8")
    job = re.search(r"\n  core-tests:\n((?:    .*\n|\s*\n)*)", workflow)
    assert job is not None
    body = job.group(1).split("\n    steps:\n", 1)[1]
    return job.group(1), ("\n" + body).split("\n      - ")[1:]


def step_limit(step: str) -> int:
    limit = re.search(r"\n        timeout-minutes: (\d+)\n", "\n" + step.strip("\n") + "\n")
    assert limit is not None, step.splitlines()[0]
    return int(limit.group(1))


class WorkflowTests(unittest.TestCase):
    def test_the_step_limit_lets_the_installer_report_its_own_error(self) -> None:
        _, steps = core_tests_job()
        install = next(step for step in steps if "id: profiler-install" in step)
        assert apt.Limits().worst_case() + 20 <= 60 * step_limit(install)

    def test_the_job_limit_never_cuts_a_step_short(self) -> None:
        job, steps = core_tests_job()
        limit = re.search(r"\n    timeout-minutes: (\d+)\n", job)
        assert limit is not None
        total = sum(step_limit(step) for step in steps)
        assert int(limit.group(1)) >= total + 2, f"steps sum to {total} minutes"

    def test_the_cache_is_saved_only_when_the_install_filled_it(self) -> None:
        # Packages that the image already has leave no cache folder, and saving a missing path warns. An exact hit
        # cannot be saved again under its own key.
        _, steps = core_tests_job()
        save = next(step for step in steps if step.startswith("name: Save the profiler archives"))
        assert "steps.profiler-cache.outputs.cache-hit != 'true'" in save
        assert "steps.profiler-install.outputs.filled == 'true'" in save
        install = next(step for step in steps if "id: profiler-install" in step)
        assert 'if [[ -f "$archives/packages.txt" ]]; then' in install

    def test_a_new_runner_image_can_reuse_the_last_archives(self) -> None:
        # The image version changes every week. Only archives that match the new image's lists install offline.
        _, steps = core_tests_job()
        key = next(step for step in steps if "id: profiler-key" in step)
        assert 'echo "key=$prefix${ImageVersion:-unknown}" >> "$GITHUB_OUTPUT"' in key
        prefix = next(
            line.strip() for line in key.splitlines() if line.strip().startswith("prefix=")
        )
        assert "ImageOS" in prefix
        assert "ImageVersion" not in prefix
        restore = next(step for step in steps if "id: profiler-cache" in step)
        assert "restore-keys: ${{ steps.profiler-key.outputs.prefix }}" in restore

    def test_a_slow_cache_service_cannot_fail_the_job(self) -> None:
        # A cache only saves time, so its steps give up as a miss or a warning inside their step limits.
        _, steps = core_tests_job()
        for marker in ("actions/setup-dotnet@", "id: profiler-cache"):
            step = next(step for step in steps if marker in step)
            assert "SEGMENT_DOWNLOAD_TIMEOUT_MINS: 1" in step, marker
        for marker in ("id: profiler-cache", "name: Save the profiler archives"):
            step = next(step for step in steps if marker in step)
            assert "continue-on-error: true" in step, marker

    def test_every_core_test_step_has_its_own_limit(self) -> None:
        # The job limit covers a slow cache miss, so it must not be what stops a hung step elsewhere.
        _, steps = core_tests_job()
        assert len(steps) >= 9
        for step in steps:
            assert step_limit(step) <= 12, step.splitlines()[0]


@unittest.skipUnless(sys.platform == "linux", "runs commands on Linux")
class HostTests(unittest.TestCase):
    def test_the_command_line_adds_sudo_only_when_needed(self) -> None:
        tail = ["timeout", "--kill-after=5", "75", "apt-get", "update"]
        assert apt.bounded(["apt-get", "update"], 75.0, sudo=True, grace=5.0) == ["sudo", *tail]
        assert apt.bounded(["apt-get", "update"], 75.0, sudo=False, grace=5.0) == tail

    def run_as_root(self, script: str) -> Result:
        with mock.patch("os.geteuid", return_value=0):
            return apt.Host(grace=1.0).run(["sh", "-c", script], 1.0)

    def test_a_busy_command_still_stops_at_its_limit(self) -> None:
        # apt's own timeout misses this case: a mirror that sends a byte every few seconds.
        result = self.run_as_root("while :; do printf x > /dev/null; sleep 0.2; done")
        assert result.timed_out, f"exit code {result.returncode}"
        assert result.seconds < 4.0

    def test_a_command_that_ignores_term_is_killed(self) -> None:
        result = self.run_as_root("trap '' TERM; while :; do sleep 0.2; done")
        assert result.timed_out, f"exit code {result.returncode}"
        assert result.seconds < 5.0

    def test_a_child_that_keeps_the_log_open_does_not_hold_the_step(self) -> None:
        start = time.monotonic()
        result = self.run_as_root("setsid sh -c 'sleep 4' & sleep 30")
        assert result.timed_out, f"exit code {result.returncode}"
        assert time.monotonic() - start < 3.5

    def test_a_query_that_hangs_gives_nothing(self) -> None:
        start = time.monotonic()
        output = io.StringIO()
        with mock.patch.object(apt, "QUERY_SECONDS", 0.5), contextlib.redirect_stdout(output):
            assert apt.Host().output(["sleep", "5"]) is None
        assert time.monotonic() - start < 3.0
        assert "::warning::sleep stopped at its 0.5 s limit." in output.getvalue()


class Mirror(http.server.ThreadingHTTPServer):
    """A local archive mirror that serves its files fast, at 20,000 B/s, a byte at a time, or not at all."""

    daemon_threads = True

    def __init__(self, files: dict[str, bytes], mode: str) -> None:
        super().__init__(("127.0.0.1", 0), MirrorHandler)
        self.files = files
        self.mode = mode
        self.requests: list[str] = []
        threading.Thread(target=self.serve_forever, daemon=True).start()

    @property
    def url(self) -> str:
        return f"http://127.0.0.1:{self.server_address[1]}/ubuntu"


class MirrorHandler(http.server.BaseHTTPRequestHandler):
    def do_GET(self) -> None:
        mirror = self.server
        assert isinstance(mirror, Mirror)
        mirror.requests.append(self.path)
        content = mirror.files.get(unquote(self.path.removeprefix("/ubuntu/")))
        if content is None or mirror.mode == "refuse":
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Length", str(len(content)))
        self.end_headers()
        with contextlib.suppress(BrokenPipeError, ConnectionResetError):
            if mirror.mode == "fast":
                self.wfile.write(content)
                return
            size, pause = (2_000, 0.1) if mirror.mode == "steady" else (1, 0.25)
            for index in range(0, len(content), size):
                self.wfile.write(content[index : index + size])
                self.wfile.flush()
                time.sleep(pause)

    def log_message(self, format: str, *args: object) -> None:  # noqa: A002 - the base class names it.
        del format, args


@unittest.skipUnless(sys.platform == "linux" and shutil.which("curl"), "needs curl on Linux")
class MirrorTests(unittest.TestCase):
    """The real curl against local mirrors: one that trickles, as in #242, and one that is fast."""

    ARCHIVES: ClassVar[dict[str, bytes]] = {
        "pool/main/a/a/a_1_all.deb": b"a" * 40_000,
        "pool/main/b/b/b_1+x_all.deb": b"b" * 40_000,
    }

    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.cache = Path(directory.name) / "cache"
        (self.cache / apt.PARTIAL).mkdir(parents=True)

    def mirror(self, mode: str) -> Mirror:
        server = Mirror(self.ARCHIVES, mode)
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        return server

    def archives(self, *mirrors: Mirror) -> list[Archive]:
        return [
            Archive(
                name=pool.rsplit("/", 1)[1],
                pool=quote(pool, safe="/"),
                size=len(content),
                sha256=hashlib.sha256(content).hexdigest(),
                source=mirrors[0].url,
                mirrors=tuple(mirror.url for mirror in mirrors),
            )
            for pool, content in self.ARCHIVES.items()
        ]

    def fetch_all(
        self, archives: list[Archive], host: apt.Host, budget: float
    ) -> tuple[str, float]:
        start = time.monotonic()
        with contextlib.redirect_stdout(io.StringIO()):
            outcome, _ = apt.fetch_all(archives, self.cache, host, budget, 0.0, [])
        return outcome, time.monotonic() - start

    def test_curl_leaves_a_mirror_that_stays_slow(self) -> None:
        slow = self.mirror("trickle")
        host = apt.Host(grace=1.0, min_rate=10_000, slow_seconds=1.0)
        target = self.cache / apt.PARTIAL / "a.deb"
        result = host.fetch(f"{slow.url}/pool/main/a/a/a_1_all.deb", target, 20.0)
        assert result.returncode == apt.CURL_TOO_SLOW, result
        assert result.seconds < 5.0

    def test_a_refusing_mirror_gives_the_http_error(self) -> None:
        refusing = self.mirror("refuse")
        target = self.cache / apt.PARTIAL / "a.deb"
        result = apt.Host(grace=1.0).fetch(
            f"{refusing.url}/pool/main/a/a/a_1_all.deb", target, 10.0
        )
        assert result.returncode == apt.CURL_HTTP_ERROR, result

    def test_a_slow_mirror_gives_way_to_a_fast_one(self) -> None:
        slow, fast = self.mirror("trickle"), self.mirror("fast")
        host = apt.Host(grace=1.0, min_rate=10_000, slow_seconds=1.0)
        outcome, elapsed = self.fetch_all(self.archives(slow, fast), host, 20.0)
        assert outcome == "done"
        assert elapsed < 8.0
        for pool, content in self.ARCHIVES.items():
            assert (self.cache / pool.rsplit("/", 1)[1]).read_bytes() == content
        # After the first archive, the slow mirror is tried last, so it is not tried again.
        assert len(slow.requests) == 1
        assert len(fast.requests) == 2

    def test_mirrors_that_are_all_slow_still_deliver_within_the_budget(self) -> None:
        # Every mirror sends below the speed limit, as #247 supposes. curl leaves each one after about 1 s. The steady
        # mirror sent the most by then, so it gets the try at any speed, and its 2 s transfer finishes.
        mirrors = [self.mirror("trickle"), self.mirror("steady"), self.mirror("trickle")]
        host = apt.Host(grace=1.0, min_rate=50_000, slow_seconds=1.0)
        archive = self.archives(*mirrors)[0]
        outcome, elapsed = self.fetch_all([archive], host, 20.0)
        assert outcome == "done"
        content = self.ARCHIVES["pool/main/a/a/a_1_all.deb"]
        assert (self.cache / archive.name).read_bytes() == content
        assert [len(mirror.requests) for mirror in mirrors] == [1, 2, 1]
        assert elapsed < 15.0

    def test_without_a_speed_limit_the_slow_mirror_uses_the_whole_budget(self) -> None:
        # The control: like apt, curl with no speed limit waits on the slow mirror, which never gives way.
        slow, fast = self.mirror("trickle"), self.mirror("fast")
        host = apt.Host(grace=1.0, min_rate=1, slow_seconds=1.0)
        outcome, elapsed = self.fetch_all(self.archives(slow, fast), host, 3.0)
        assert outcome == "failed"
        assert elapsed >= 3.0
        assert len(slow.requests) == 1
        assert not any(self.cache.glob("*.deb"))


def build_package(folder: Path, name: str, pre_depends: str | None = None) -> Path:
    root = folder / name
    (root / "DEBIAN").mkdir(parents=True)
    (root / "usr" / "share" / "doc" / name).mkdir(parents=True)
    (root / "usr" / "share" / "doc" / name / "README").write_text(name, encoding="utf-8")
    control = [
        f"Package: {name}",
        "Version: 1.0",
        "Architecture: all",
        "Maintainer: DxAudio CI <ci@example.invalid>",
        "Description: test package for the apt installer",
    ]
    if pre_depends:
        control.append(f"Pre-Depends: {pre_depends}")
    (root / "DEBIAN" / "control").write_text("\n".join(control) + "\n", encoding="utf-8")
    archive = folder / f"{name}_1.0_all.deb"
    builder = shutil.which("dpkg-deb")
    assert builder is not None
    subprocess.run(
        [builder, "--build", "--root-owner-group", str(root), str(archive)],
        check=True,
        capture_output=True,
    )
    return archive


def make_root(folder: Path) -> Path:
    """An empty system root that dpkg and apt can install into without root."""
    for path in ("var/lib/dpkg/info", "var/lib/dpkg/updates", "var/lib/dpkg/triggers"):
        (folder / path).mkdir(parents=True)
    for path in ("var/cache/apt/archives/partial", "var/log", "etc/apt/apt.conf.d"):
        (folder / path).mkdir(parents=True)
    for path in ("var/lib/dpkg/status", "var/lib/dpkg/available", "etc/apt/apt.conf"):
        (folder / path).touch()
    return folder


@unittest.skipUnless(
    all(shutil.which(tool) for tool in ("apt-get", "dpkg", "dpkg-deb", "dpkg-query")),
    "needs apt and dpkg",
)
class PreDependencyTests(unittest.TestCase):
    """mono-gac pre-depends on mono-runtime-common, and both come from the cache (#242)."""

    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.folder = Path(directory.name)
        self.base = build_package(self.folder, "dxtest-base")
        self.top = build_package(self.folder, "dxtest-top", pre_depends="dxtest-base")

    def dpkg_options(self, root: Path) -> list[str]:
        return [
            f"--root={root}",
            "--force-not-root",
            "--force-script-chrootless",
            f"--log={root}/var/log/dpkg.log",
        ]

    def installed(self, root: Path) -> list[str]:
        query = [
            "dpkg-query",
            f"--admindir={root}/var/lib/dpkg",
            "--show",
            "--showformat=${db:Status-Status}\\n",
        ]
        ended = subprocess.run(
            [*query, "dxtest-base", "dxtest-top"], capture_output=True, text=True, check=False
        )
        return ended.stdout.split()

    def test_one_dpkg_call_cannot_install_a_pre_dependency(self) -> None:
        # The control: the old cached install ran exactly this, and it fails.
        root = make_root(self.folder / "dpkg-root")
        command = ["dpkg", *self.dpkg_options(root), "--install", str(self.base), str(self.top)]
        ended = subprocess.run(command, capture_output=True, text=True, check=False)
        assert ended.returncode != 0
        assert "pre-dependency problem" in ended.stderr

    def test_the_cached_install_configures_a_pre_dependency_first(self) -> None:
        root = make_root(self.folder / "apt-root")
        # Point apt at the empty root, and keep this machine's apt configuration out.
        config = self.folder / "apt.conf"
        dpkg = "".join(f' "{value}";' for value in self.dpkg_options(root))
        config.write_text(
            f'Dir "{root}/";\nDir::State::status "{root}/var/lib/dpkg/status";\n'
            f'Debug::NoLocking "true";\nDPkg::Use-Pty "false";\nDPkg::Options {{{dpkg} }};\n',
            encoding="utf-8",
        )
        sources = self.folder / "sources"
        sources.mkdir()
        command = apt.install_command([self.top, self.base], sources)
        environment = {**os.environ, "APT_CONFIG": str(config)}
        ended = subprocess.run(
            command, capture_output=True, text=True, env=environment, check=False
        )
        assert ended.returncode == 0, ended.stdout + ended.stderr
        assert self.installed(root) == ["installed", "installed"]


if __name__ == "__main__":
    unittest.main()
