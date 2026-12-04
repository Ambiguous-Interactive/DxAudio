"""Test the cache-first, time-bounded apt installer that CI uses for the DSP instruction profiler (#242)."""

from __future__ import annotations

import contextlib
import io
import tempfile
import unittest
from pathlib import Path
from typing import TYPE_CHECKING
from unittest import mock

import install_apt_packages as apt
from install_apt_packages import Result

if TYPE_CHECKING:
    from collections.abc import Sequence

PACKAGES = ("mono-runtime", "valgrind")
LIMIT = 75.0
DOWNLOADED = ("libmono_6.8_all.deb", "valgrind_3.22_amd64.deb")


def step_of(command: Sequence[str]) -> str:
    if command[0] == "dpkg-query":
        return "query"
    if command[0] == "dpkg":
        return "dpkg"
    if list(command[:2]) == ["apt-get", "update"]:
        return "update"
    if "--download-only" in command:
        return "download"
    return "install"


class FakeSystem:
    """Plays apt, dpkg and dpkg-query against an archive directory, and records each command."""

    def __init__(
        self,
        archives: Path,
        exits: dict[str, list[int]] | None = None,
        *,
        installed: bool = False,
    ) -> None:
        self.archives = archives
        self.exits = exits or {}
        self.installed = installed
        self.commands: list[list[str]] = []
        self.limits: list[float] = []

    def __call__(self, command: Sequence[str], limit: float) -> Result:
        self.commands.append(list(command))
        self.limits.append(limit)
        step = step_of(command)
        if step == "query":
            state = "installed" if self.installed else "not-installed"
            return Result(0, 0.1, "".join(f"{state}\n" for _ in PACKAGES))
        planned = self.exits.get(step, [])
        code = planned.pop(0) if planned else 0
        if code == 0 and step == "download":
            for name in DOWNLOADED:
                (self.archives / name).write_bytes(b"deb")
        if code == 0 and step in ("dpkg", "install"):
            self.installed = True
        return Result(code, 1.0)

    def steps(self) -> list[str]:
        return [step_of(command) for command in self.commands if step_of(command) != "query"]

    def command(self, step: str) -> list[str]:
        return next(command for command in self.commands if step_of(command) == step)


class InstallTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        root = Path(directory.name)
        self.cache = root / "cache"
        self.archives = root / "archives"
        self.archives.mkdir()

    def install(self, system: FakeSystem) -> tuple[int, str]:
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = apt.install(PACKAGES, self.cache, self.archives, system, LIMIT)
        return code, output.getvalue()

    def fill_cache(self, packages: str) -> None:
        self.cache.mkdir()
        for name in ("b_2_all.deb", "a_1_amd64.deb"):
            (self.cache / name).write_bytes(b"deb")
        (self.cache / apt.MANIFEST).write_text(f"{packages}\n", encoding="utf-8")

    def test_installed_packages_need_no_step(self) -> None:
        system = FakeSystem(self.archives, installed=True)
        code, _ = self.install(system)
        assert (code, system.steps()) == (0, [])

    def test_a_cache_hit_installs_with_no_network(self) -> None:
        self.fill_cache("mono-runtime valgrind")
        system = FakeSystem(self.archives)
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["dpkg"])
        cached = [str(self.cache / "a_1_amd64.deb"), str(self.cache / "b_2_all.deb")]
        assert system.command("dpkg") == ["dpkg", "--install", *cached]
        assert "with no network" in output

    def test_a_cache_of_other_packages_downloads(self) -> None:
        self.fill_cache("mono-runtime")
        system = FakeSystem(self.archives)
        code, _ = self.install(system)
        assert (code, system.steps()) == (0, ["download", "install"])

    def test_a_failed_cached_install_falls_back_to_a_download(self) -> None:
        self.fill_cache("mono-runtime valgrind")
        system = FakeSystem(self.archives, {"dpkg": [1]})
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["dpkg", "download", "install"])
        assert "::warning::Installing the cached archives failed with exit code 1" in output

    def test_a_miss_caches_only_what_it_downloaded(self) -> None:
        (self.archives / "unrelated_1_all.deb").write_bytes(b"deb")
        system = FakeSystem(self.archives)
        code, _ = self.install(system)
        assert (code, system.steps()) == (0, ["download", "install"])
        assert sorted(path.name for path in self.cache.glob("*.deb")) == list(DOWNLOADED)
        manifest = (self.cache / apt.MANIFEST).read_text(encoding="utf-8")
        assert manifest == "mono-runtime valgrind\n"
        assert "--no-download" in system.command("install")

    def test_a_failed_download_refreshes_the_lists_once(self) -> None:
        system = FakeSystem(self.archives, {"download": [124]})
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["download", "update", "download", "install"])
        assert "stopped at its 75 s limit; refreshing the lists" in output

    def test_a_stalled_mirror_fails_after_three_bounded_steps(self) -> None:
        system = FakeSystem(self.archives, {"download": [124, 137]})
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["download", "update", "download"])
        assert "::error::Downloading with refreshed package lists stopped at its 75 s" in output
        assert "::error::Could not install mono-runtime valgrind" in output
        assert not self.cache.exists(), "a failed run must not leave a cache to save"

    def test_a_failed_refresh_stops_before_a_second_download(self) -> None:
        system = FakeSystem(self.archives, {"download": [100], "update": [100]})
        code, _ = self.install(system)
        assert (code, system.steps()) == (1, ["download", "update"])

    def test_every_step_has_the_limit(self) -> None:
        system = FakeSystem(self.archives, {"download": [124]})
        self.install(system)
        assert set(system.limits) == {LIMIT}

    def test_network_steps_bound_apt_and_fail_on_a_missed_index(self) -> None:
        system = FakeSystem(self.archives, {"download": [124]})
        self.install(system)
        for step in ("download", "update"):
            assert "Acquire::http::Timeout=15" in system.command(step)
            assert "Acquire::https::Timeout=15" in system.command(step)
        assert "--error-on=any" in system.command("update")


class BoundedTests(unittest.TestCase):
    def test_the_command_line_adds_sudo_only_when_needed(self) -> None:
        tail = ["timeout", "--kill-after=10", "75", "apt-get", "update"]
        assert apt.bounded(["apt-get", "update"], 75.0, root=False) == ["sudo", *tail]
        assert apt.bounded(["apt-get", "update"], 75.0, root=True) == tail

    def test_a_command_that_keeps_printing_still_stops_at_its_limit(self) -> None:
        # apt's own timeout misses this case: a mirror that sends a byte every few seconds.
        trickle = ["sh", "-c", "while :; do printf x; sleep 0.2; done"]
        output = io.StringIO()
        with mock.patch("os.geteuid", return_value=0), contextlib.redirect_stdout(output):
            result = apt.run_bounded(trickle, 1.0)
        assert result.timed_out, f"exit code {result.returncode}"
        assert result.seconds < 5.0
        assert "x" in result.output


if __name__ == "__main__":
    unittest.main()
