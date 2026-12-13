"""Negative controls for the pinned coverage audit."""

from __future__ import annotations

import inspect
import io
import json
import os
import re
import shlex
import signal
import socket
import subprocess
import sys
import threading
import time
from collections import Counter
from contextlib import ExitStack, contextmanager, redirect_stderr, redirect_stdout
from copy import deepcopy
from pathlib import Path
from runpy import run_path
from tempfile import TemporaryDirectory
from time import monotonic
from typing import Sequence
from unittest import TestCase, main, mock, skipIf

import unity_helpers_coverage as coverage
import unity_helpers_source_checks as source_checks
from unity_helpers_coverage import action_pin_violations, audit, is_support_operation, workflow_command_exists


class IndependentCheckTests(TestCase):
    def test_workers_overlap_and_all_failures_reach_the_caller(self) -> None:
        barrier = threading.Barrier(3, timeout=10)
        failure = subprocess.CalledProcessError(7, ["analyzer"])

        def exception() -> None:
            barrier.wait()
            raise ValueError("missing receipt")

        def failed_command() -> None:
            barrier.wait()
            raise failure

        def check() -> list[str]:
            barrier.wait()
            return ["source violation"]

        problems = coverage.run_independent({"fixtures": exception, "command": failed_command, "source": check})
        self.assertEqual(["fixtures: missing receipt", f"command: {failure}", "source violation"], problems)

    def test_empty_reports_and_successful_commands_pass(self) -> None:
        self.assertEqual(coverage.run_independent({"checks": lambda: [], "tests": lambda: None}), [])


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

    def test_manual_build_output_and_sample_checks_need_live_commands(self) -> None:
        policy = json.loads(coverage.COVERAGE.read_text(encoding="utf-8"))
        enforced = {
            (kind, check): policy["gates"][row["gate"]]
            for row in policy["mappings"]
            if row["status"] == "enforced"
            for kind, checks in row["checks"].items()
            for check in checks
        }
        cases = (
            ("workflow:deploy-pages/build", "5 Build with MkDocs", "docs/site~/build.mjs"),
            ("workflow:deploy-pages/build", "6 Validate build output", "test -s index.html"),
            ("workflow:validate-docs/build-mkdocs-test", "4 Build MkDocs site", "docs/site~/build.mjs"),
            ("workflow:validate-docs/build-mkdocs-test", "5 Verify build output", "test -s index.html"),
            ("contract", "extract-doc-samples", "compile_docs_snippets.py"),
            ("command", "lint:doc-samples", "unity_validation.py concurrent"),
        )
        for kind, check, command in cases:
            with self.subTest(check=check):
                gate = enforced.get((kind, check))
                if gate is None:
                    self.fail(f"missing manual check {check}")
                self.assertIn(command, gate["run"])
                target = self.root / gate["path"]
                source = (coverage.ROOT / gate["path"]).read_text(encoding="utf-8")
                target.write_text(source, encoding="utf-8")
                self.assertTrue(workflow_command_exists(self.root, gate))
                target.write_text(source.replace(gate["run"], "echo skipped"), encoding="utf-8")
                self.assertFalse(workflow_command_exists(self.root, gate))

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


SHELL_OPERATORS = frozenset({"&&", "||", ";", "|", "&"})
PARITY_HELPER_NAMES = frozenset({
    "main",
    "run_independent",
    "stop_active_on_sigterm",
    "read_json",
    "workflow_steps",
    "is_support_operation",
    "workflow_command_exists",
})


def _is_redirection(token: str) -> bool:
    return any(operator in token for operator in (">", "<"))


def _extract_coverage_invocations(tokens: Sequence[str]) -> list[list[str]]:
    invocations: list[list[str]] = []
    index = 0
    while index < len(tokens):
        if Path(tokens[index].replace("\\", "/")).name == "unity_helpers_coverage.py":
            args: list[str] = []
            index += 1
            while index < len(tokens) and tokens[index] not in SHELL_OPERATORS:
                if _is_redirection(tokens[index]):
                    index += 2
                    continue
                if tokens[index].isdigit() and index + 1 < len(tokens) and _is_redirection(tokens[index + 1]):
                    index += 3
                    continue
                args.append(tokens[index])
                index += 1
            invocations.append(args)
        else:
            index += 1
    return invocations


def _tokenize_shell_line(line: str) -> list[str]:
    lexer = shlex.shlex(line, posix=True, punctuation_chars=True)
    lexer.whitespace_split = True
    lexer.commenters = "#"
    return list(lexer)


def _ci_upstream_invocations(root: Path) -> list[list[str]]:
    workflow = (root / ".github/workflows/ci.yml").read_text(encoding="utf-8")
    disabled = ("false", "${{ false }}")
    optional = ("true", "${{ true }}")
    invocations: list[list[str]] = []
    for steps in coverage.workflow_steps(workflow).values():
        if any(step.get("job-if") in disabled or step.get("job-continue-on-error") in optional for step in steps):
            continue
        for step in steps:
            if step.get("if") in disabled or step.get("continue-on-error") in optional:
                continue
            script = re.sub(r"\\\r?\n", " ", step.get("run", ""))
            for line in script.splitlines():
                if "unity_helpers_coverage.py" not in line:
                    continue
                invocations.extend(_extract_coverage_invocations(_tokenize_shell_line(line)))
    return invocations


def _gate_upstream_invocations(root: Path) -> tuple[list[list[str]], list[list[str]], list[list[str]]]:
    scripts_dir = str(root / "scripts")
    added = scripts_dir not in sys.path
    previous_dont_write_bytecode = sys.dont_write_bytecode
    if added:
        sys.path.insert(0, scripts_dir)
    try:
        import gate  # type: ignore[import-not-found]
    finally:
        sys.dont_write_bytecode = previous_dont_write_bytecode
        if added and scripts_dir in sys.path:
            sys.path.remove(scripts_dir)

    def collect(steps: Sequence[object]) -> list[list[str]]:
        found: list[list[str]] = []
        for step in steps:
            found.extend(_extract_coverage_invocations(step.args))  # type: ignore[attr-defined]
        return found

    static = collect(gate.ALL_STEPS)
    scoped_no_csharp = collect(
        [
            step
            for _, lane in gate.scoped_lanes(
                gate.DiffScope(
                    changed_csharp=(),
                    format_changed=False,
                    analysis_changed=False,
                    markdown_changed=False,
                    documentation_changed=False,
                    package_changed=False,
                    self_tests_run=False,
                )
            )
            for step in lane
        ]
    )
    scoped_with_csharp = collect(
        [
            step
            for _, lane in gate.scoped_lanes(gate.DiffScope(changed_csharp=("Runtime/Core/AudioMath.cs",)))
            for step in lane
        ]
    )
    return static, scoped_no_csharp, scoped_with_csharp


def _references_root(value: object, root: Path, root_text: str, root_posix: str) -> bool:
    if isinstance(value, Path):
        return value == root or root in value.parents
    if isinstance(value, str):
        return root_text in value or root_posix in value.replace("\\", "/")
    if isinstance(value, dict):
        return any(_references_root(item, root, root_text, root_posix) for item in value.values())
    if isinstance(value, (list, tuple, set, frozenset)):
        return any(_references_root(item, root, root_text, root_posix) for item in value)
    return False


def _trace_upstream_run(
    argv: Sequence[str], *, pending: set[tuple[str, str]] | None = None
) -> tuple[int, set[str], set[str]]:
    """Run unity_helpers_coverage.main with lightweight stubs and record every policy that inspects ROOT."""
    repo_policies: set[str] = set()
    all_calls: set[str] = set()
    fake_coverage = {"revision": "a" * 40}
    fake_expected = {"workflow_operations": {}}
    pending_checks = set(pending or ())

    with TemporaryDirectory(prefix="dxaudio-parity-") as folder:
        sentinel_root = Path(folder) / "dxaudio-repo-sentinel"
        sentinel_text = str(sentinel_root)
        sentinel_posix = sentinel_root.as_posix()

        def fake_read_json(path: Path) -> dict:
            if path == coverage.COVERAGE:
                return fake_coverage
            if path == coverage.INVENTORY:
                return fake_expected
            raise AssertionError(f"unexpected read_json path: {path}")

        def fake_subprocess_run(command: Sequence[object], *args: object, **kwargs: object) -> subprocess.CompletedProcess[str]:
            del args
            script = Path(str(command[0])).name if command else "unknown"
            for token in command:
                token_text = str(token)
                if token_text.endswith((".py", ".js", ".cjs", ".ps1", ".sh")):
                    script = Path(token_text).name
                    break
            label = f"subprocess:{script}"
            all_calls.add(label)
            if _references_root(command, sentinel_root, sentinel_text, sentinel_posix) or _references_root(
                kwargs.get("cwd"), sentinel_root, sentinel_text, sentinel_posix
            ):
                repo_policies.add(label)
            return subprocess.CompletedProcess(list(command), 0)

        with ExitStack() as stack:
            stack.enter_context(mock.patch.object(sys, "argv", ["unity_helpers_coverage.py", *argv]))
            stack.enter_context(mock.patch.object(coverage, "ROOT", sentinel_root))
            stack.enter_context(mock.patch.object(coverage, "read_json", side_effect=fake_read_json))
            stack.enter_context(mock.patch.object(coverage.subprocess, "run", side_effect=fake_subprocess_run))

            for name, attribute in list(vars(coverage).items()):
                if name in PARITY_HELPER_NAMES or not callable(attribute):
                    continue
                module_name = getattr(attribute, "__module__", "")
                if module_name not in (coverage.__name__, source_checks.__name__) and not module_name.startswith("portable_"):
                    continue
                if isinstance(attribute, type):
                    continue
                return_annotation = str(inspect.signature(attribute).return_annotation)

                def make_spy(func_name: str, returns_list: bool):
                    def spy(*args: object, **kwargs: object) -> object:
                        all_calls.add(func_name)
                        if _references_root((args, kwargs), sentinel_root, sentinel_text, sentinel_posix):
                            repo_policies.add(func_name)
                        if func_name == "audit":
                            return ([], set(pending_checks), Counter(pending=len(pending_checks)))
                        if func_name == "inventory":
                            return fake_expected
                        if returns_list:
                            return []
                        return None

                    return spy

                returns_list = "list[" in return_annotation or return_annotation == "list"
                stack.enter_context(mock.patch.object(coverage, name, side_effect=make_spy(name, returns_list)))

            stack.enter_context(redirect_stdout(io.StringIO()))
            stack.enter_context(redirect_stderr(io.StringIO()))
            exit_code = coverage.main()

    return exit_code, repo_policies, all_calls


def _upstream_policy_gaps(
    ci_invocations: Sequence[Sequence[str]], gate_invocations: Sequence[Sequence[str]]
) -> tuple[set[str], bool, set[str], set[str], set[str]]:
    ci_policies: set[str] = set()
    ci_all_calls: set[str] = set()
    ci_requires_complete = False
    for argv in ci_invocations:
        exit_code, policies, calls = _trace_upstream_run(argv)
        if exit_code != 0:
            raise AssertionError(f"CI upstream invocation {list(argv)} exited {exit_code}")
        ci_policies.update(policies)
        ci_all_calls.update(calls)
        pending_exit, _, _ = _trace_upstream_run(argv, pending={("lint", "pending-policy")})
        ci_requires_complete = ci_requires_complete or pending_exit != 0

    gate_policies: set[str] = set()
    gate_all_calls: set[str] = set()
    gate_requires_complete = False
    for argv in gate_invocations:
        exit_code, policies, calls = _trace_upstream_run(argv)
        if exit_code != 0:
            raise AssertionError(f"Gate upstream invocation {list(argv)} exited {exit_code}")
        gate_policies.update(policies)
        gate_all_calls.update(calls)
        pending_exit, _, _ = _trace_upstream_run(argv, pending={("lint", "pending-policy")})
        gate_requires_complete = gate_requires_complete or pending_exit != 0

    return (
        ci_policies - gate_policies,
        ci_requires_complete and not gate_requires_complete,
        gate_policies,
        ci_all_calls,
        gate_all_calls,
    )


class GateUpstreamParityTests(TestCase):
    """The local gate must run every repository-source policy that CI's upstream step runs (#285)."""

    def test_gate_runs_every_repository_source_policy_that_ci_runs(self) -> None:
        root = Path(__file__).resolve().parents[2]
        ci_invocations = _ci_upstream_invocations(root)
        self.assertTrue(ci_invocations, "ci.yml must run unity_helpers_coverage.py")
        static, scoped_no_csharp, scoped_with_csharp = _gate_upstream_invocations(root)
        self.assertTrue(static, "scripts/gate.py must run unity_helpers_coverage.py")
        self.assertEqual(scoped_no_csharp, static, "diff scoping must not drop or weaken the upstream step")
        self.assertEqual(scoped_with_csharp, static, "diff scoping must keep the upstream step when C# changes")

        missing, missing_complete, gate_policies, ci_all_calls, gate_all_calls = _upstream_policy_gaps(
            ci_invocations, static
        )
        self.assertEqual(
            sorted(missing),
            [],
            f"scripts/gate.py omits repository-source policies that ci.yml runs: {sorted(missing)}",
        )
        self.assertFalse(missing_complete, "scripts/gate.py must require complete coverage when ci.yml does")
        expected_core_policies = {
            "audit",
            "check_pinned_sdk",
            "action_pin_violations",
            "run_source_checks",
            "run_portable_checks",
            "run_doc_checks",
            "run_tool_checks",
            "run_git_checks",
            "run_test_checks",
            "run_contract_controls",
            "run_unsafe_checks",
            "run_syntax_checks",
            "subprocess:portable_build_lock.py",
        }
        self.assertTrue(
            expected_core_policies <= gate_policies,
            f"the gate parity probe missed expected policies: {sorted(expected_core_policies - gate_policies)}",
        )
        self.assertEqual(
            ci_all_calls - gate_all_calls,
            {"run_language_fixtures", "run_analyzer_fixtures"},
            "only upstream-only fixture suites may stay outside the local gate",
        )

    def test_parity_fails_when_gate_leaves_out_a_ci_policy(self) -> None:
        ci_invocations = [["--validate", "--analyzer-fixtures", "--require-complete"]]
        missing_without_validate, _, _, _, _ = _upstream_policy_gaps(ci_invocations, [["--require-complete"]])
        self.assertTrue(
            {"run_source_checks", "run_unsafe_checks", "run_syntax_checks", "subprocess:portable_build_lock.py"}
            <= missing_without_validate
        )
        _, missing_complete, _, _, _ = _upstream_policy_gaps(ci_invocations, [["--validate"]])
        self.assertTrue(missing_complete)
        missing_when_absent, _, _, _, _ = _upstream_policy_gaps(ci_invocations, [])
        self.assertTrue({"run_unsafe_checks", "run_syntax_checks"} <= missing_when_absent)

    def test_invocation_parser_and_root_matcher_handle_shell_forms_and_subpaths(self) -> None:
        self.assertEqual(
            _extract_coverage_invocations(_tokenize_shell_line("python3 .github/checks/test_unity_helpers_coverage.py")),
            [],
        )
        chained = (
            "python3 .github/checks/unity_helpers_coverage.py --validate --require-complete; "
            "python3 .github/checks/unity_helpers_coverage.py --lint-action-pins 2>&1"
        )
        self.assertEqual(
            _extract_coverage_invocations(_tokenize_shell_line(chained)),
            [["--validate", "--require-complete"], ["--lint-action-pins"]],
        )
        with TemporaryDirectory(prefix="dxaudio-root-match-") as folder:
            sentinel = Path(folder) / "dxaudio-sentinel"
            self.assertTrue(_references_root(sentinel / "Runtime", sentinel, str(sentinel), sentinel.as_posix()))
            backslash_child = sentinel.as_posix().replace("/", "\\") + "\\Runtime"
            self.assertTrue(_references_root(backslash_child, sentinel, str(sentinel), sentinel.as_posix()))
            self.assertTrue(_references_root(sentinel.as_posix() + "/Runtime", sentinel, str(sentinel), sentinel.as_posix()))
            self.assertFalse(_references_root(Path(folder) / "other-root", sentinel, str(sentinel), sentinel.as_posix()))


class TimedProcessTreeTests(TestCase):
    """Timed subprocesses in unity_helpers_source_checks stop their whole process tree (#257)."""

    def test_cancellation_before_or_during_launch_never_waits_on_an_untracked_command(self) -> None:
        def interrupt(_process: subprocess.Popen[str]) -> bool:
            handler = signal.getsignal(signal.SIGTERM)
            assert callable(handler)
            handler(signal.SIGTERM, None)
            return True

        commands = (
            lambda: source_checks.fetch_once(["git"], ""),
            lambda: source_checks.run_timed(["check"], timeout=1, capture_output=True),
        )
        for command in commands:
            for phase in ("before", "registration", "sigterm"):
                if phase == "sigterm" and sys.platform == "win32":
                    continue
                with self.subTest(command=command, phase=phase), ExitStack() as stack:
                    stack.enter_context(mock.patch.object(source_checks, "environment", return_value={}))
                    registry = stack.enter_context(mock.patch.object(source_checks, "_ACTIVE_PROCESSES"))
                    launch = stack.enter_context(mock.patch.object(subprocess, "Popen"))
                    stop = stack.enter_context(mock.patch.object(source_checks, "stop"))
                    close = stack.enter_context(mock.patch.object(source_checks, "close_pipes"))
                    registry.cancelled = phase == "before"
                    registry.register.side_effect = interrupt if phase == "sigterm" else [False]
                    child = launch.return_value
                    child.communicate.return_value = (None, None)
                    with self.assertRaises(SystemExit if phase == "sigterm" else InterruptedError):
                        command()
                    child.communicate.assert_not_called()
                    if phase == "before":
                        launch.assert_not_called()
                    else:
                        registry.register.assert_called_once_with(child)
                        stop.assert_called_once_with(child, grace=0.0)
                        close.assert_called_once_with(child)

    def _assert_terminated(self, pid: int) -> None:
        from process_tree import wait_for_process_exit

        self.assertTrue(
            wait_for_process_exit(pid, timeout_seconds=2.0),
            f"descendant pid {pid} stayed alive after timeout",
        )

    def test_run_timed_stops_grandchild_holding_inherited_pipe_open(self) -> None:
        with TemporaryDirectory(prefix="dxaudio-timed-inherited-") as folder:
            root = Path(folder)
            pid_file = root / "grandchild.pid"
            grandchild = root / "grandchild.py"
            child = root / "child.py"
            driver = root / "driver.py"
            grandchild.write_text(
                "import os, pathlib, sys, time\n"
                "pathlib.Path(sys.argv[1]).write_text(str(os.getpid()), encoding='utf-8')\n"
                "print('grandchild-inherited', flush=True)\n"
                "time.sleep(60)\n",
                encoding="utf-8",
            )
            child.write_text(
                "import subprocess, sys\n"
                "subprocess.run([sys.executable, sys.argv[1], sys.argv[2]], check=False)\n",
                encoding="utf-8",
            )
            checks_dir = Path(__file__).resolve().parent
            timeout = 3.5 if sys.platform == "win32" else 1.2
            driver.write_text(
                f"import subprocess, sys\n"
                f"sys.path.insert(0, {str(checks_dir)!r})\n"
                "import unity_helpers_source_checks as sc\n"
                "try:\n"
                f"    sc.run_timed([sys.executable, {str(child)!r}, {str(grandchild)!r}, {str(pid_file)!r}], check=True, timeout={timeout!r}, grace=0.3)\n"
                "except subprocess.TimeoutExpired:\n"
                "    print('inner-timed-out', flush=True)\n"
                "    sys.exit(0)\n"
                "sys.exit(2)\n",
                encoding="utf-8",
            )
            start = monotonic()
            completed = subprocess.run(
                [sys.executable, str(driver)],
                capture_output=True,
                text=True,
                encoding="utf-8",
                errors="replace",
                check=False,
                timeout=25,
            )
            self.assertLess(monotonic() - start, 20.0)
            self.assertEqual(completed.returncode, 0, completed.stdout + completed.stderr)
            self.assertIn("grandchild-inherited", completed.stdout)
            self.assertIn("inner-timed-out", completed.stdout)
            self.assertTrue(pid_file.is_file())
            self._assert_terminated(int(pid_file.read_text(encoding="utf-8").strip()))

    def test_run_timed_stops_grandchild_with_captured_output(self) -> None:
        with TemporaryDirectory(prefix="dxaudio-timed-captured-") as folder:
            root = Path(folder)
            pid_file = root / "grandchild.pid"
            grandchild = root / "grandchild.py"
            child = root / "child.py"
            grandchild.write_text(
                "import os, pathlib, signal, sys, time\n"
                "if hasattr(signal, 'SIGTERM'):\n"
                "    signal.signal(signal.SIGTERM, signal.SIG_IGN)\n"
                "pathlib.Path(sys.argv[1]).write_text(str(os.getpid()), encoding='utf-8')\n"
                "print('grandchild-captured', flush=True)\n"
                "time.sleep(60)\n",
                encoding="utf-8",
            )
            child.write_text(
                "import subprocess, sys\n"
                "subprocess.run([sys.executable, sys.argv[1], sys.argv[2]], check=False)\n",
                encoding="utf-8",
            )
            timeout = 3.5 if sys.platform == "win32" else 1.2
            start = monotonic()
            with self.assertRaises(subprocess.TimeoutExpired) as caught:
                source_checks.run_timed(
                    [sys.executable, str(child), str(grandchild), str(pid_file)],
                    capture_output=True,
                    text=True,
                    timeout=timeout,
                    grace=0.3,
                )
            self.assertLess(monotonic() - start, 20.0)
            captured = caught.exception.stdout
            if isinstance(captured, bytes):
                captured = captured.decode("utf-8", errors="replace")
            self.assertIn("grandchild-captured", captured or "")
            self.assertTrue(pid_file.is_file())
            self._assert_terminated(int(pid_file.read_text(encoding="utf-8").strip()))

    @skipIf(sys.platform == "win32", "check_shell_portability runs bash in Unix CI and the local gate")
    def test_check_shell_portability_stops_hung_bash_child_tree(self) -> None:
        with TemporaryDirectory(prefix="dxaudio-shell-timeout-") as folder:
            root = Path(folder)
            pid_file = root / "sleep.pid"
            upstream = root / "test-shell-portability.sh"
            upstream.write_text(
                "#!/usr/bin/env bash\n"
                'SCRIPT_DIR="$(cd "$(dirname "$0")" && pwd)"\n'
                'REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"\n'
                "# B2: Unity test runner\n"
                "echo skipped\n"
                "# Section C:\n"
                "find \"$REPO_ROOT/scripts\" -name '*.sh' >/dev/null 2>&1 || true\n"
                "find \"$REPO_ROOT/scripts/unity\" -name '*.sh' >/dev/null 2>&1 || true\n"
                f"(sleep 60 & echo $! > {shlex.quote(str(pid_file))}; echo shell-child-started; wait)\n"
                "# Section G:\n"
                "echo skipped\n"
                "# Summary\n"
                "echo done\n",
                encoding="utf-8",
            )
            driver = root / "shell-driver.py"
            checks_dir = Path(__file__).resolve().parent
            driver.write_text(
                "import pathlib, subprocess, sys\n"
                f"sys.path.insert(0, {str(checks_dir)!r})\n"
                "import unity_helpers_source_checks as sc\n"
                "sc.SHELL_PORTABILITY_TIMEOUT = 1.0\n"
                "sc.STOP_GRACE = 0.3\n"
                "try:\n"
                f"    sc.check_shell_portability(pathlib.Path({str(root)!r}), pathlib.Path({str(upstream)!r}))\n"
                "except subprocess.TimeoutExpired:\n"
                "    print('shell-portability-timed-out', flush=True)\n"
                "    sys.exit(0)\n"
                "sys.exit(2)\n",
                encoding="utf-8",
            )
            start = monotonic()
            completed = subprocess.run(
                [sys.executable, str(driver)],
                capture_output=True,
                text=True,
                encoding="utf-8",
                errors="replace",
                check=False,
                timeout=15,
            )
            self.assertLess(monotonic() - start, 12.0)
            self.assertEqual(completed.returncode, 0, completed.stdout + completed.stderr)
            self.assertIn("shell-child-started", completed.stdout)
            self.assertIn("shell-portability-timed-out", completed.stdout)
            self.assertTrue(pid_file.is_file())
            self._assert_terminated(int(pid_file.read_text(encoding="utf-8").strip()))

    @skipIf(sys.platform == "win32", "SIGTERM propagation to nested sessions applies on POSIX")
    def test_sigterm_to_supervisor_stops_nested_run_timed_session(self) -> None:
        for threaded in (False, True):
            with self.subTest(threaded=threaded):
                self._check_supervisor(threaded)

    def _check_supervisor(self, threaded: bool) -> None:
        with TemporaryDirectory(prefix="dxaudio-sigterm-nested-") as folder:
            root = Path(folder)
            pid_file = root / "grandchild.pid"
            grandchild = root / "grandchild.py"
            child = root / "child.py"
            supervisor = root / "supervisor.py"
            grandchild.write_text(
                "import os, pathlib, sys, time\n"
                "pathlib.Path(sys.argv[1]).write_text(str(os.getpid()), encoding='utf-8')\n"
                "time.sleep(60)\n",
                encoding="utf-8",
            )
            child.write_text(
                "import subprocess, sys\n"
                "subprocess.run([sys.executable, sys.argv[1], sys.argv[2]], check=False)\n",
                encoding="utf-8",
            )
            checks_dir = Path(__file__).resolve().parent
            supervisor.write_text(
                "import sys\n"
                f"sys.path.insert(0, {str(checks_dir)!r})\n"
                "import unity_helpers_source_checks as sc\n"
                "import unity_helpers_coverage as coverage\n"
                "def command():\n"
                f"    sc.run_timed([sys.executable, {str(child)!r}, {str(grandchild)!r}, {str(pid_file)!r}], check=True, timeout=60.0)\n"
                + ("coverage.run_independent({'probe': command})\n" if threaded else "command()\n"),
                encoding="utf-8",
            )
            process = subprocess.Popen(
                [sys.executable, str(supervisor)],
                stdin=subprocess.DEVNULL,
                stdout=subprocess.PIPE,
                stderr=subprocess.STDOUT,
                text=True,
                start_new_session=True,
            )
            try:
                deadline = monotonic() + 10.0
                while not pid_file.is_file() or not pid_file.read_text(encoding="utf-8").strip():
                    self.assertLess(monotonic(), deadline, "nested grandchild never started")
                    time.sleep(0.05)
                grandchild_pid = int(pid_file.read_text(encoding="utf-8").strip())
                os.killpg(process.pid, signal.SIGTERM)
                process.communicate(timeout=10.0)
                self._assert_terminated(grandchild_pid)
            finally:
                if process.poll() is None:
                    os.killpg(process.pid, signal.SIGKILL)
                    process.wait()
                if process.stdout:
                    process.stdout.close()


if __name__ == "__main__":
    main()
