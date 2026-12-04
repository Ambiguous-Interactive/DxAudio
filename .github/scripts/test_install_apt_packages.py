"""Test the cache-first, time-bounded apt installer that CI uses for the DSP instruction profiler (#242)."""

from __future__ import annotations

import contextlib
import io
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import unittest
from pathlib import Path
from typing import TYPE_CHECKING
from unittest import mock

import install_apt_packages as apt
from install_apt_packages import Limits, Result

if TYPE_CHECKING:
    from collections.abc import Sequence

PACKAGES = ("mono-runtime", "valgrind")
LIMITS = Limits(install=60.0, network=120.0)
DOWNLOADED = ("libmono_6.8_all.deb", "valgrind_3.22_amd64.deb")
WORKFLOW = Path(__file__).resolve().parents[1] / "workflows" / "ci.yml"


def step_of(command: Sequence[str]) -> str:
    if command[0] == "rm":
        return "tidy"
    if list(command[:2]) == ["apt-get", "update"]:
        return "update"
    if "--download-only" in command:
        return "download"
    return "install"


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
    """Plays apt and dpkg against a cache folder, and records each command."""

    def __init__(
        self,
        exits: dict[str, list[int]] | None = None,
        *,
        installed: bool = False,
        install_works: bool = True,
    ) -> None:
        self.exits = exits or {}
        self.installed = installed
        self.install_works = install_works
        self.commands: list[list[str]] = []
        self.limits: list[float] = []
        self.offline: list[bool] = []

    def run(self, command: Sequence[str], limit: float) -> Result:
        self.commands.append(list(command))
        self.limits.append(limit)
        step = step_of(command)
        planned = self.exits.get(step, [])
        code = planned.pop(0) if planned else 0
        if step == "download":
            # Like apt, leave a lock and a partial folder, and finish the archives only on success.
            target = Path(option(command, "Dir::Cache::Archives"))
            (target / "partial").mkdir(exist_ok=True)
            (target / "lock").touch()
            if code == 0:
                for name in DOWNLOADED:
                    (target / name).write_bytes(b"deb")
        elif step == "tidy":
            for path in map(Path, command[3:]):
                if path.is_dir():
                    shutil.rmtree(path)
                elif path.exists():
                    path.unlink()
        elif step == "install":
            self.offline.append(shows_no_source(command))
            if code == 0 and self.install_works:
                self.installed = True
        return Result(code, 1.0)

    def states(self, packages: Sequence[str]) -> list[str]:
        return ["installed" if self.installed else "not-installed" for _ in packages]

    def steps(self) -> list[str]:
        return [step_of(command) for command in self.commands]

    def command(self, step: str, index: int = 0) -> list[str]:
        return [command for command in self.commands if step_of(command) == step][index]


class InstallTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory()
        self.addCleanup(directory.cleanup)
        self.cache = Path(directory.name) / "cache"

    def install(self, system: FakeSystem) -> tuple[int, str]:
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            code = apt.install(PACKAGES, self.cache, system, LIMITS)
        return code, output.getvalue()

    def fill_cache(self, packages: str) -> list[Path]:
        self.cache.mkdir()
        for name in ("b_2_all.deb", "a_1_amd64.deb"):
            (self.cache / name).write_bytes(b"deb")
        (self.cache / apt.MANIFEST).write_text(f"{packages}\n", encoding="utf-8")
        return [self.cache / "a_1_amd64.deb", self.cache / "b_2_all.deb"]

    def cache_files(self) -> list[str]:
        return sorted(path.name for path in self.cache.iterdir())

    def test_installed_packages_need_no_step(self) -> None:
        system = FakeSystem(installed=True)
        code, _ = self.install(system)
        assert (code, system.steps()) == (0, [])

    def test_a_cache_hit_installs_the_archive_files_with_apt_and_no_source(self) -> None:
        cached = self.fill_cache("mono-runtime valgrind")
        system = FakeSystem()
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["install"])
        command = system.command("install")
        # One `dpkg --install` cannot install mono-gac, which pre-depends on mono-runtime-common.
        assert command[: len(apt.APT_INSTALL)] == list(apt.APT_INSTALL)
        assert command[-2:] == [str(path) for path in cached]
        assert system.offline == [True]
        assert "with no network" in output

    def test_a_cache_of_other_packages_is_replaced(self) -> None:
        self.fill_cache("mono-runtime")
        system = FakeSystem()
        code, _ = self.install(system)
        assert (code, system.steps()) == (0, ["download", "tidy", "install"])
        assert self.cache_files() == sorted([*DOWNLOADED, apt.MANIFEST])

    def test_a_failed_cached_install_downloads_again(self) -> None:
        self.fill_cache("mono-runtime valgrind")
        system = FakeSystem({"install": [100]})
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["install", "download", "tidy", "install"])
        assert "::warning::Installing the cached archives failed with exit code 100" in output

    def test_a_cached_install_that_stalls_stops(self) -> None:
        self.fill_cache("mono-runtime valgrind")
        system = FakeSystem({"install": [124]})
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["install"])
        assert "::error::Installing the cached archives stopped at its 60 s limit" in output

    def test_an_install_that_leaves_a_package_out_fails(self) -> None:
        system = FakeSystem(install_works=False)
        code, output = self.install(system)
        assert code == 1
        assert (
            "Installing the downloaded archives ended, but left a package not installed" in output
        )

    def test_a_miss_downloads_into_the_cache_and_installs_from_it(self) -> None:
        system = FakeSystem()
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["download", "tidy", "install"])
        download = system.command("download")
        assert option(download, "Dir::Cache::Archives") == f"{self.cache}/"
        assert option(download, "APT::Sandbox::User") == "root"
        assert system.command("install")[-2:] == [str(self.cache / name) for name in DOWNLOADED]
        assert system.offline == [True]
        assert self.cache_files() == sorted([*DOWNLOADED, apt.MANIFEST])
        manifest = (self.cache / apt.MANIFEST).read_text(encoding="utf-8")
        assert manifest == "mono-runtime valgrind\n"
        assert "from 2 downloaded archives, and cached them" in output

    def test_a_timed_out_download_tries_again_without_a_refresh(self) -> None:
        system = FakeSystem({"download": [124]})
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["download", "download", "tidy", "install"])
        assert "::warning::Download attempt 1 of 3 stopped at its 120 s limit." in output

    def test_a_killed_download_counts_as_timed_out(self) -> None:
        system = FakeSystem({"download": [-9, 137]})
        code, _ = self.install(system)
        assert (code, system.steps()) == (
            0,
            ["download", "download", "download", "tidy", "install"],
        )

    def test_a_failed_download_refreshes_the_lists_once(self) -> None:
        system = FakeSystem({"download": [100]})
        code, output = self.install(system)
        assert (code, system.steps()) == (0, ["download", "update", "download", "tidy", "install"])
        assert "refreshing the package lists" in output

    def test_a_failed_refresh_still_tries_the_download(self) -> None:
        # Another source, such as packages.microsoft.com, can fail the refresh without harm to these packages.
        system = FakeSystem({"download": [100], "update": [100]})
        code, _ = self.install(system)
        assert (code, system.steps()) == (0, ["download", "update", "download", "tidy", "install"])

    def test_a_second_failure_after_a_refresh_stops(self) -> None:
        system = FakeSystem({"download": [100, 100]})
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["download", "update", "download", "tidy"])
        assert "failed with exit code 100 after 1 s, with refreshed package lists" in output

    def test_a_refresh_that_stalls_stops(self) -> None:
        system = FakeSystem({"download": [100], "update": [124]})
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["download", "update", "tidy"])
        assert "::error::Refreshing the package lists stopped at its 120 s limit." in output

    def test_a_stalled_mirror_stops_after_every_attempt_and_tidies(self) -> None:
        system = FakeSystem({"download": [124, 124, 124]})
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["download", "download", "download", "tidy"])
        assert "::error::The download did not finish in 3 attempts." in output
        assert "::error::Could not download the archives for mono-runtime valgrind" in output
        assert self.cache_files() == [], "root-owned apt files must not stay in the cache"

    def test_the_last_failed_attempt_does_not_refresh(self) -> None:
        system = FakeSystem({"download": [124, 124, 100]})
        code, output = self.install(system)
        assert (code, system.steps()) == (1, ["download", "download", "download", "tidy"])
        assert "and no attempt is left to use refreshed lists" in output

    def test_a_folder_that_is_not_a_cache_is_left_alone(self) -> None:
        self.cache.mkdir()
        (self.cache / "notes.txt").write_text("keep", encoding="utf-8")
        (self.cache / "old_1_all.deb").write_bytes(b"deb")
        system = FakeSystem()
        code, output = self.install(system)
        assert (code, system.steps()) == (1, [])
        assert "holds notes.txt, so it is not an archive cache" in output
        assert self.cache_files() == ["notes.txt", "old_1_all.deb"]

    def test_archives_left_by_a_failed_download_are_replaced(self) -> None:
        self.cache.mkdir()
        (self.cache / "old_1_all.deb").write_bytes(b"deb")
        system = FakeSystem()
        code, _ = self.install(system)
        assert code == 0
        assert self.cache_files() == sorted([*DOWNLOADED, apt.MANIFEST])

    def test_each_step_has_its_limit(self) -> None:
        self.fill_cache("mono-runtime valgrind")
        system = FakeSystem({"install": [100], "download": [100]})
        self.install(system)
        limits = dict(zip(system.steps(), system.limits, strict=True))
        assert system.steps() == ["install", "download", "update", "download", "tidy", "install"]
        assert limits == {
            "install": LIMITS.install,
            "download": LIMITS.network,
            "update": LIMITS.network,
            "tidy": apt.TIDY_SECONDS,
        }

    def test_a_limit_that_would_turn_off_timeout_is_refused(self) -> None:
        # The install must not start: a regression here would run the real apt.
        never = mock.patch.object(apt, "install", side_effect=AssertionError("installed"))
        for value in ("0", "-5", "nan", "inf"):
            code: object = None
            with never, contextlib.redirect_stderr(io.StringIO()):
                try:
                    apt.main(["--cache", str(self.cache), "--network-seconds", value, "sl"])
                except SystemExit as stop:
                    code = stop.code
            assert code == 2, value

    def test_network_steps_limit_apt_and_tolerate_other_sources(self) -> None:
        system = FakeSystem({"download": [100]})
        self.install(system)
        for step in ("download", "update"):
            assert "Acquire::http::Timeout=15" in system.command(step)
            assert "Acquire::https::Timeout=15" in system.command(step)
        assert "--error-on=any" not in system.command("update")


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
        # Packages that the image already has leave no cache folder, and saving a missing path warns.
        _, steps = core_tests_job()
        save = next(step for step in steps if step.startswith("name: Save the profiler archives"))
        assert "steps.profiler-install.outputs.filled == 'true'" in save
        install = next(step for step in steps if "id: profiler-install" in step)
        assert 'if [[ -f "$archives/packages.txt" ]]; then' in install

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
        assert apt.bounded(["apt-get", "update"], 75.0, root=False, grace=5.0) == ["sudo", *tail]
        assert apt.bounded(["apt-get", "update"], 75.0, root=True, grace=5.0) == tail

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
