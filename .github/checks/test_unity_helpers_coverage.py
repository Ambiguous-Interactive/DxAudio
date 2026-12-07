"""Negative controls for the pinned coverage audit."""

import json
import os
import re
import shlex
import signal
import socket
import subprocess
import sys
from contextlib import contextmanager
from copy import deepcopy
from pathlib import Path
from runpy import run_path
from tempfile import TemporaryDirectory
from time import monotonic
from unittest import TestCase, main, mock, skipIf

import unity_helpers_coverage as coverage
import unity_helpers_source_checks as source_checks
from unity_helpers_coverage import action_pin_violations, audit, is_support_operation, workflow_command_exists


class CoverageTests(TestCase):
    def setUp(self) -> None:
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.workflow = self.root / ".github/workflows/ci.yml"
        self.workflow.parent.mkdir(parents=True)
        self.workflow.write_text(
            "jobs:\n  check:\n    steps:\n"
            "      - uses: actions/checkout@" + "a" * 40 + "\n"
            "      - run: |\n          python3 gate.py\n",
            encoding="utf-8",
        )
        (self.root / "gate.py").touch()
        self.inventory = {"revision": "pin", "checks": {"lint": ["unsafe"]}}
        self.coverage = {
            "revision": "pin",
            "gates": {
                "gate": {"path": ".github/workflows/ci.yml", "job": "check", "run": "python3 gate.py", "files": ["gate.py"]}
            },
            "mappings": [
                {"status": "enforced", "gate": "gate", "evidence": "test.py", "checks": {"lint": ["unsafe"]}}
            ],
        }

    def test_coverage_requires_both_a_live_gate_and_a_mapping(self) -> None:
        errors, pending, totals = audit(self.root, self.inventory, self.coverage)
        self.assertEqual(errors, [])
        self.assertEqual(pending, set())
        self.assertEqual(totals["enforced"], 1)

        self.workflow.write_text("jobs:\n  check:\n    steps:\n      - run: echo skipped\n", encoding="utf-8")
        errors, _, _ = audit(self.root, self.inventory, self.coverage)
        self.assertIn("is absent", errors[0])

        coverage = deepcopy(self.coverage)
        coverage["mappings"].clear()
        errors, pending, _ = audit(self.root, self.inventory, coverage)
        self.assertEqual(pending, {("lint", "unsafe")})
        self.assertIn("upstream check lint/unsafe has no decision", errors)
        self.inventory["checks"]["lint"].append("new-check")
        errors, pending, _ = audit(self.root, self.inventory, self.coverage)
        self.assertEqual(pending, {("lint", "new-check")})
        self.assertIn("upstream check lint/new-check has no decision", errors)

    def test_disabled_steps_do_not_prove_a_gate(self) -> None:
        for guard in ("if: false", "continue-on-error: true"):
            with self.subTest(guard=guard):
                self.workflow.write_text(
                    f"jobs:\n  check:\n    steps:\n      - {guard}\n        run: python3 gate.py\n",
                    encoding="utf-8",
                )
                errors, _, _ = audit(self.root, self.inventory, self.coverage)
                self.assertIn("is absent", errors[0])

    def test_pin_check_catches_tags_in_both_step_forms(self) -> None:
        self.assertEqual(action_pin_violations(self.root), [])
        self.workflow.write_text(
            "jobs:\n  check:\n    steps:\n"
            "      - uses: actions/checkout@v4\n"
            "      - name: Setup\n        uses: 'actions/setup-dotnet@main'\n"
            "      - uses: ./local\n",
            encoding="utf-8",
        )
        self.assertEqual(len(action_pin_violations(self.root)), 2)

    def test_action_coverage_survives_a_repin_and_requires_the_named_live_step(self) -> None:
        action = "org/build-lock/.github/actions/require-current-pr-head"
        gate = {
            "path": ".github/workflows/ci.yml",
            "job": "check",
            "uses": action,
            "step": "Check head after validation",
        }
        for ref, suffix, covered in (
            (f"{action}@{'a' * 40}", " # v1.0.0", True),
            (f"'{action}@{'b' * 40}'", " # v1.0.1", True),
            (f"{action}@v1", "", False),
            (f"other/{action.split('/', 1)[1]}@{'c' * 40}", "", False),
            (f"{action}@{'d' * 40}", "\n        if: false", False),
            (f"{action}@{'d' * 40}", "\n        continue-on-error: true", False),
        ):
            with self.subTest(ref=ref, suffix=suffix):
                self.workflow.write_text(
                    "jobs:\n  check:\n    steps:\n"
                    "      - name: Check head before validation\n"
                    f"        uses: {action}@{'a' * 40}\n"
                    "      - name: Check head after validation\n"
                    f"        uses: {ref}{suffix}\n",
                    encoding="utf-8",
                )
                self.assertEqual(workflow_command_exists(self.root, gate), covered)

    def test_workflow_inventory_distinguishes_checks_from_operations(self) -> None:
        self.assertTrue(is_support_operation({"name": "Checkout package sources", "uses": "actions/checkout@v4"}))
        self.assertTrue(is_support_operation({"name": "Upload docs", "uses": "actions/upload-artifact@v4"}))
        self.assertFalse(is_support_operation({"name": "Validate publication manifest", "run": "python3 validate.py"}))
        self.assertFalse(is_support_operation({"name": "Build and test Core", "run": "dotnet test"}))

    def test_text_policy_rejects_crlf_bom_and_case_redundancy(self) -> None:
        root = Path(__file__).resolve().parents[2]
        policy = run_path(str(root / ".github/scripts/check_text_files.py"))
        self.assertEqual(policy["text_problems"](b"correct\n", final_newline=True), [])
        self.assertCountEqual(
            policy["text_problems"](b"\xef\xbb\xbftwo\r\nlines", final_newline=True),
            ["unexpected UTF-8 BOM", "expected LF line endings", "missing final newline"],
        )
        self.assertEqual(policy["spelling_problems"](["DxAudio", "SoundCue"]), [])
        self.assertEqual(policy["spelling_problems"](["DxAudio", "dxaudio"]), ["case-redundant spelling word: dxaudio"])


# An upload-pack that, on its first run, sends everything before the pack and then nothing; later runs are normal.
STALLING_UPLOAD_PACK = """
import os, subprocess, sys, time
marker, repository = sys.argv[1], sys.argv[2]
if os.path.exists(marker):
    os.execvp("git", ["git", "upload-pack", repository])
open(marker, "w").close()
child = subprocess.Popen(["git", "upload-pack", repository], stdout=subprocess.PIPE)
sent = b""
while chunk := os.read(child.stdout.fileno(), 65536):
    tail = sent[-8:]
    at = (tail + chunk).find(b"packfile\\n")
    if at < 0:
        os.write(1, chunk)
        sent += chunk
        continue
    os.write(1, chunk[: at - len(tail) + 9])
    time.sleep(600)
"""


def git_version() -> tuple[int, ...]:
    return tuple(int(part) for part in re.findall(r"[0-9]+", subprocess.check_output(["git", "--version"], text=True))[:3])


def unreachable() -> str:
    """A URL whose port refuses every connection."""
    with socket.socket() as probe:
        probe.bind(("127.0.0.1", 0))
        return f"http://127.0.0.1:{probe.getsockname()[1]}/unity-helpers.git"


class UpstreamFetchTests(TestCase):
    """The upstream fetch against a local remote that refuses, one that never answers, and one that goes away (#279)."""

    def setUp(self) -> None:
        # The fixture's own git calls must not reach a repository that the caller names, as a git hook can.
        isolated = mock.patch.dict(os.environ, source_checks.environment(), clear=True)
        isolated.start()
        self.addCleanup(isolated.stop)
        scratch = TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.folder = Path(scratch.name)
        origin = self.folder / "origin"
        files = {
            "scripts/a.py": "a\n",
            "scripts/b.py": "b\n",
            "docs/c.md": "c\n",
            **{path: "[]\n" for path in coverage.REGISTRIES.values()},
            coverage.DIAGNOSTICS: 'Id = "WUH001";\n',
            coverage.PACKAGE: json.dumps({"scripts": {"lint": "node lint.js"}}) + "\n",
            f"{coverage.WORKFLOWS}/ci.yml": "jobs:\n  check:\n    steps:\n      - run: npm run lint\n",
        }
        for name, text in files.items():
            (origin / name).parent.mkdir(parents=True, exist_ok=True)
            (origin / name).write_text(text, encoding="utf-8")
        git = ["git", "-C", str(origin), "-c", "user.name=DxAudio", "-c", "user.email=ci@example.invalid"]
        subprocess.run(["git", "init", "--quiet", str(origin)], check=True)
        subprocess.run([*git, "add", "."], check=True)
        subprocess.run([*git, "commit", "--quiet", "-m", "origin"], check=True)
        # The settings that let a blob-less clone fetch a commit, and then single files, by name, as GitHub does.
        subprocess.run([*git, "config", "uploadpack.allowFilter", "true"], check=True)
        subprocess.run([*git, "config", "uploadpack.allowAnySHA1InWant", "true"], check=True)
        self.url = origin.as_uri()
        self.revision = subprocess.check_output([*git, "rev-parse", "HEAD"], text=True).strip()
        self.clone = self.folder / "clone"
        pause = mock.patch.object(source_checks, "sleep")
        self.sleep = pause.start()
        self.addCleanup(pause.stop)

    def fetch(self, url: str) -> None:
        with mock.patch.object(source_checks, "UPSTREAM", url):
            source_checks.fetch(self.clone, self.revision)

    def point_origin_at(self, url: str) -> None:
        subprocess.run(["git", "-C", str(self.clone), "remote", "set-url", "origin", url], check=True)

    @contextmanager
    def cut_after_prefetch(self, module: object):
        """Make the remote unreachable right after each prefetch, so that what follows must need no network."""
        real = source_checks.prefetch

        def prefetch_then_cut(*args: object) -> None:
            real(*args)
            self.point_origin_at(unreachable())

        with mock.patch.object(module, "prefetch", side_effect=prefetch_then_cut):
            yield

    def test_staging_needs_the_network_only_for_its_one_fetch(self) -> None:
        self.fetch(self.url)
        staged = self.folder / "staged"
        with self.cut_after_prefetch(source_checks):
            source_checks.stage_paths(self.clone, self.revision, staged, ("scripts",))
        self.assertEqual((staged / "scripts/a.py").read_text(encoding="utf-8"), "a\n")
        self.assertEqual((staged / "scripts/b.py").read_text(encoding="utf-8"), "b\n")
        # A read of a file that no prefetch asked for fails at once, and does not try the network.
        missed = subprocess.run(
            ["git", "-C", str(self.clone), "show", f"{self.revision}:docs/c.md"],
            capture_output=True, text=True, env=source_checks.offline(),
        )
        self.assertNotEqual(missed.returncode, 0)
        # git reads GIT_NO_LAZY_FETCH from 2.44.1. 2.44.0 and older lines before their fix releases try the remote.
        if (2, 44, 1) <= git_version():
            self.assertNotIn("unable to access", missed.stderr)
        self.sleep.assert_not_called()

    def test_the_inventory_needs_the_network_only_for_its_one_fetch(self) -> None:
        self.fetch(self.url)
        with self.cut_after_prefetch(coverage):
            found = coverage.inventory(self.clone, self.revision)
        self.assertEqual(set(found["sources"]), {*coverage.REGISTRIES.values(), coverage.DIAGNOSTICS, coverage.PACKAGE, f"{coverage.WORKFLOWS}/ci.yml"})
        self.assertEqual(found["checks"]["diagnostic"], ["WUH001"])
        # A second inventory finds every file already in the clone, so it needs no network at all.
        self.assertEqual(coverage.inventory(self.clone, self.revision), found)

    def test_the_caller_repository_stays_out_of_the_clone(self) -> None:
        caller = self.folder / "caller"
        subprocess.run(["git", "init", "--quiet", str(caller)], check=True)
        with mock.patch.dict(os.environ, {"GIT_DIR": str(caller / ".git")}):
            self.fetch(self.url)
            source_checks.stage_paths(self.clone, self.revision, self.folder / "staged", ("scripts",))
            found = coverage.inventory(self.clone, self.revision)
        self.assertTrue((self.folder / "staged/scripts/a.py").is_file())
        self.assertEqual(found["checks"]["diagnostic"], ["WUH001"])
        self.assertFalse((caller / ".git/shallow").exists())
        remotes = subprocess.run(["git", "-C", str(caller), "remote"], capture_output=True, text=True, check=True)
        self.assertEqual(remotes.stdout, "")

    def test_a_fetch_tries_again_after_a_refused_connection(self) -> None:
        self.sleep.side_effect = lambda _: self.point_origin_at(self.url)
        self.fetch(unreachable())
        self.assertEqual(self.sleep.call_args_list, [mock.call(source_checks.FETCH_PAUSES[0])])
        staged = self.folder / "staged"
        source_checks.stage_paths(self.clone, self.revision, staged, ("docs",))
        self.assertEqual((staged / "docs/c.md").read_text(encoding="utf-8"), "c\n")

    def test_a_remote_that_stays_unreachable_fails_after_three_attempts(self) -> None:
        with self.assertRaisesRegex(ValueError, "failed 3 times; the last attempt failed with exit code 128"):
            self.fetch(unreachable())
        self.assertEqual(self.sleep.call_args_list, [mock.call(pause) for pause in source_checks.FETCH_PAUSES])

    @skipIf(sys.platform == "win32", "No Windows host has run the stalling upload-pack; the forced stop covers Windows")
    def test_a_first_fetch_stopped_inside_its_pack_can_try_again(self) -> None:
        # git holds its shallow.lock while the pack arrives. A stop that git can handle lets it remove the lock.
        self.stall_inside_the_pack_once()

    @skipIf(sys.platform == "win32", "No Windows host has run the stalling upload-pack")
    def test_a_first_fetch_forced_to_stop_inside_its_pack_can_try_again(self) -> None:
        def force(process: subprocess.Popen[str]) -> None:
            # As taskkill /F does on Windows: git has no chance to remove its shallow.lock.
            os.killpg(process.pid, signal.SIGKILL)
            process.wait()

        with mock.patch.object(source_checks, "stop", side_effect=force):
            self.stall_inside_the_pack_once()

    def stall_inside_the_pack_once(self) -> None:
        """Stall the first fetch inside its pack until its limit, then check that the next attempt works."""
        marker = self.folder / "stalled-once"
        script = self.folder / "stalling_upload_pack.py"
        script.write_text(STALLING_UPLOAD_PACK, encoding="utf-8")
        program = " ".join(shlex.quote(part) for part in (sys.executable, str(script), str(marker)))
        # A global setting, because the fetch leaves out the caller's repository settings.
        config = self.folder / "gitconfig"
        config.write_text(f'[remote "origin"]\n\tuploadpack = {program}\n', encoding="utf-8")
        with mock.patch.dict(os.environ, {"GIT_CONFIG_GLOBAL": str(config)}), mock.patch.object(source_checks, "FETCH_SECONDS", 2.0):
            self.fetch(self.url)
        self.assertTrue(marker.exists())
        self.assertEqual(self.sleep.call_args_list, [mock.call(source_checks.FETCH_PAUSES[0])])
        self.assertFalse((self.clone / ".git/shallow.lock").exists())

    @skipIf(sys.platform == "win32", "Windows stops the process tree with taskkill")
    def test_a_stop_after_the_fetch_ended_still_returns(self) -> None:
        process = subprocess.Popen([sys.executable, "-c", "pass"], text=True, start_new_session=True)
        # As on a system that refuses a signal to a group whose processes have all stopped.
        with mock.patch.object(source_checks.os, "killpg", side_effect=ProcessLookupError):
            source_checks.stop(process)
        self.assertEqual(process.returncode, 0)

    def test_a_remote_that_never_answers_stops_each_attempt_at_its_limit(self) -> None:
        # The server takes each connection into its queue, and never answers.
        server = socket.create_server(("127.0.0.1", 0))
        self.addCleanup(server.close)
        start = monotonic()
        with mock.patch.object(source_checks, "FETCH_SECONDS", 1.0):
            with self.assertRaisesRegex(ValueError, "failed 3 times; the last attempt stopped at its 1 s limit"):
                self.fetch(f"http://127.0.0.1:{server.getsockname()[1]}/unity-helpers.git")
        self.assertLess(monotonic() - start, 10.0)
        # The limit stops git's transport helper too, so each connection that it opened is closed, not left waiting.
        server.settimeout(1.0)
        closed = 0
        while True:
            try:
                connection, _ = server.accept()
            except socket.timeout:
                break
            with connection:
                connection.settimeout(2.0)
                request = b""
                while chunk := connection.recv(65536):
                    request += chunk
            self.assertIn(b"/unity-helpers.git/info/refs", request)
            closed += 1
        self.assertGreaterEqual(closed, 1)


if __name__ == "__main__":
    main()
