#!/usr/bin/env python3
"""Gate plan self-tests (typed Python port of ``test-gate.ps1``, issue #171).

The plan is the gate's contract: every check the ladder requires appears
exactly once, with its command and dependencies, and nothing executes.
Every case from the PowerShell original is kept with the same assertions;
only the driver language changed.
"""

from __future__ import annotations

import json
import math
import os
import re
import signal
import subprocess
import sys
import time
from pathlib import Path
from typing import Any, Dict, List, Optional, Sequence, Tuple

sys.dont_write_bytecode = True

from _test_helpers import (
    assert_exit_code,
    assert_true,
    failure_count,
    find_python,
    new_temp_root,
    remove_temp_root,
    run_case,
    run_cases,
    write_fixture_file,
)

TESTS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TESTS_DIR.parent.parent
GATE_PATH = REPO_ROOT / "scripts" / "gate.py"
if str(TESTS_DIR.parent) not in sys.path:
    sys.path.insert(0, str(TESTS_DIR.parent))
import process_tree  # noqa: E402


def invoke_gate(python: str, arguments: Sequence[str]) -> Tuple[str, int]:
    """Run the gate with the given arguments and return (merged output, exit code)."""
    completed = subprocess.run(
        [python, str(GATE_PATH), *arguments],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    return (completed.stdout or "") + (completed.stderr or ""), completed.returncode


def load_plan(output: str) -> Dict[str, Any]:
    """Parse the plan JSON the gate prints on stdout."""
    return json.loads(output)


def lane_names(plan: Dict[str, Any]) -> List[str]:
    return [lane["name"] for lane in plan["lanes"]]


def step_names(plan: Dict[str, Any]) -> List[str]:
    return [step["name"] for lane in plan["lanes"] for step in lane["steps"]]


def case_plan_prints_the_full_lane_table(python: str) -> None:
    output, exit_code = invoke_gate(python, ["--plan"])
    assert_exit_code(0, f"the plan must exit 0 (got {exit_code}): {output}", exit_code)
    plan = load_plan(output)
    assert_true(plan["schema"] == 1, f"the plan must carry schema 1, got {plan['schema']}")
    names = lane_names(plan)
    assert_true(
        ",".join(names) == "csharp,markdown,harness,tests,pack",
        f"the plan must list the five lanes in order, got: {','.join(names)}",
    )
    steps = step_names(plan)
    assert_true(len(steps) == 33, f"the plan must list 33 steps, got {len(steps)}")
    assert_true(len(steps) == len(set(steps)), "step names must be unique")
    for name in steps:
        assert_true(
            re.fullmatch(r"[a-z]+\.[a-z-]+", name) is not None,
            f"step names must be lane-qualified, got: {name}",
        )


def case_plan_carries_commands_and_dependencies(python: str) -> None:
    output, _ = invoke_gate(python, ["--plan"])
    plan = load_plan(output)
    steps: Dict[str, Dict[str, Any]] = {}
    for lane in plan["lanes"]:
        for step in lane["steps"]:
            assert_true(len(step["args"]) >= 1, f"step {step['name']} must carry a command")
            assert_true(step["title"], f"step {step['name']} must carry a title")
            timeout = step.get("timeout_seconds")
            assert_true(
                isinstance(timeout, (int, float)) and not isinstance(timeout, bool) and math.isfinite(timeout) and timeout > 0,
                f"step {step['name']} must carry a positive finite timeout_seconds, got {timeout!r}",
            )
            steps[step["name"]] = step
            if any(argument.endswith(".py") for argument in step["args"]):
                assert_true(
                    step["args"][0] == python,
                    f"{step['name']} must reuse the active interpreter without provisioning another environment: {step['args']}",
                )
    assert_true(
        ",".join(steps["csharp.null-assertions"]["after"]) == "csharp.format",
        "the null-assertions lint must run after the CSharpier format",
    )
    assert_true(
        ",".join(steps["harness.skills-index"]["after"]) == "markdown.format",
        "the harness lane must wait for Markdown formatting, which rewrites .llm files",
    )
    assert_true(
        ",".join(steps["harness.skills-index-drift"]["after"]) == "harness.skills-index",
        "the drift check must run after the index regeneration",
    )
    for dependency in steps["harness.skills-index-drift"]["after"]:
        assert_true(dependency in steps, f"dependency {dependency} must exist")
    # A lane runs its steps in order: the SDK check names a stale SDK before the restore fails without naming it (#244).
    csharp = [step["name"] for step in next(lane for lane in plan["lanes"] if lane["name"] == "csharp")["steps"]]
    assert_true(
        csharp[:2] == ["csharp.sdk", "csharp.tool-restore"],
        f"the SDK check must run first in the C# lane, right before the tool restore, got: {csharp}",
    )
    assert_true(
        steps["csharp.sdk"]["args"][1:] == ["scripts/dotnet_sdk_check.py"],
        f"the SDK step must run the SDK check, got: {steps['csharp.sdk']['args']}",
    )
    # An --only run of any C# tool step, and the execution cases below, must name an old SDK before the restore fails.
    assert_true(
        steps["csharp.tool-restore"]["after"] == ["csharp.sdk"],
        f"the restore must wait for the SDK check, got: {steps['csharp.tool-restore']['after']}",
    )
    assert_true(
        steps["harness.captures"]["args"][1:] == ["scripts/unity/unity_validation.py", "check-manual-captures"],
        "the gate must verify manual screenshots without starting Unity",
    )
    assert_true(
        steps["harness.captures"]["after"] == ["csharp.format"],
        "verify the screenshot inputs after CSharpier finishes writing the editor sources",
    )
    # --only can omit earlier steps in the same lane. Each reader must
    # name the formatters it needs even when it runs alone (#485).
    for reader in ("pack.npm-pack", "csharp.analysis", "harness.text", "harness.upstream-coverage"):
        assert_true(
            set(steps[reader]["after"]) == {"csharp.format", "markdown.format"},
            f"{reader} must wait for both formatters, got {steps[reader]['after']}",
        )
    for reader in ("harness.brand", "csharp.playmode"):
        assert_true(
            steps[reader]["after"] == ["csharp.format"],
            f"{reader} must wait for CSharpier, got {steps[reader]['after']}",
        )
    # CI runs the same npm script, so the gate and CI lint workflows with the same pinned tools (#256).
    assert_true(
        steps["harness.workflows"]["args"] == ["npm", "run", "lint:workflows"],
        f"the workflow step must run the script that CI runs, got: {steps['harness.workflows']['args']}",
    )
    assert_true(
        steps["harness.yaml"]["args"] == ["npm", "run", "lint:yaml"],
        f"the gate must run yamllint before CI does, got: {steps['harness.yaml']['args']}",
    )


def case_plan_marks_the_drift_check_as_an_empty_output_check(python: str) -> None:
    output, _ = invoke_gate(python, ["--plan"])
    plan = load_plan(output)
    checks: Dict[str, Optional[str]] = {}
    for lane in plan["lanes"]:
        for step in lane["steps"]:
            checks[step["name"]] = step["check"]
    assert_true(
        checks["harness.skills-index-drift"] == "empty-output",
        "the skills index drift check must require empty output",
    )
    with_checks = [name for name, check in checks.items() if check and name != "harness.skills-index-drift"]
    assert_true(
        len(with_checks) == 0,
        f"only the drift check may carry a check, got: {','.join(with_checks)}",
    )


def case_plan_resolves_every_program(python: str) -> None:
    output, _ = invoke_gate(python, ["--plan"])
    plan = load_plan(output)
    assert_true(
        len(plan["unresolved_programs"]) == 0,
        f"every step program must resolve on PATH, unresolved: {','.join(plan['unresolved_programs'])}",
    )


# --only re-runs a failed step without retyping the lane: the requested step
# plus every transitive dependency, and nothing else.
def case_only_selects_the_requested_steps_with_dependencies(python: str) -> None:
    output, exit_code = invoke_gate(python, ["--plan", "--only", "harness.skills-index-drift"])
    assert_exit_code(0, f"the plan must exit 0 (got {exit_code}): {output}", exit_code)
    plan = load_plan(output)
    selected = step_names(plan)
    assert_true(
        ",".join(selected) == "markdown.format,harness.skills-index,harness.skills-index-drift",
        f"the selection must keep the requested step and its dependencies, got: {','.join(selected)}",
    )


def case_only_scopes_formatter_dependencies() -> None:
    from contextlib import redirect_stdout
    from io import StringIO
    from unittest.mock import patch

    import gate

    csharp = ["csharp.sdk", "csharp.tool-restore", "csharp.format"]
    with patch.object(gate, "resolve_base_sha", return_value="HEAD"), patch.object(gate, "scan_diff_scope") as scan:
        for scope, expected in (
            (gate.DiffScope(changed_csharp=(), markdown_changed=False), ["harness.text"]),
            (gate.DiffScope(changed_csharp=()), ["markdown.format", "harness.text"]),
            (gate.DiffScope(markdown_changed=False), [*csharp, "harness.text"]),
            (gate.DiffScope(), [*csharp, "markdown.format", "harness.text"]),
        ):
            scan.return_value = scope
            with patch.object(gate, "Gate") as runner, redirect_stdout(StringIO()):
                gate.main(["--only", "harness.text"])
                lanes = runner.call_args.args[0]
            actual = [step.name for _, lane in lanes for step in lane]
            assert_true(actual == expected, f"expected {expected}, got {actual}")


def case_only_fails_on_unknown_step_names(python: str) -> None:
    output, exit_code = invoke_gate(python, ["--only", "bogus.step"])
    assert_exit_code(2, f"an unknown step must exit 2 (got {exit_code}): {output}", exit_code)
    assert_true("bogus.step" in output, "the error must name the unknown step")


# The gate orchestrates the non-Unity ladder; the Unity suites are a separate
# host-dependent gate and must never appear in the step table.
def case_plan_excludes_the_unity_suites(python: str) -> None:
    output, _ = invoke_gate(python, ["--plan"])
    plan = load_plan(output)
    commands = [" ".join(step["args"]) for lane in plan["lanes"] for step in lane["steps"]]
    unity_commands = [command for command in commands if any(mark in command for mark in ("runTests", "testPlatform", "-runTests"))]
    assert_true(len(unity_commands) == 0, f"no step may launch a Unity suite, got: {'; '.join(unity_commands)}")


# A failed step must never report without a reason: a launch failure reaches
# the console and the report JSON, and an unusable git in the environment
# block degrades to null instead of crashing the gate (PR #172 review).
def case_launch_failure_surfaces_the_reason_in_console_and_report(python: str) -> None:
    temp_root = new_temp_root(prefix="gate-launchfail-")
    report_path = temp_root / "report.json"
    output, exit_code = invoke_gate_stripped_path(python, ["--only", "csharp.tool-restore", "--report", str(report_path)])
    assert_exit_code(1, f"a failed launch must exit 1 (got {exit_code}): {output}", exit_code)
    assert_true(
        "program not found on PATH: 'dotnet'" in output,
        f"the console must name the missing program: {output}",
    )
    assert_true("Traceback" not in output, f"a launch failure must not crash with a traceback: {output}")
    assert_true("No dotnet is on PATH" in output, f"the restore's SDK check must name the missing dotnet: {output}")
    assert_true(report_path.exists(), "the report must still be written after a launch failure")
    report = json.loads(report_path.read_text(encoding="utf-8"))
    step = next(step for step in report["steps"] if step["name"] == "csharp.tool-restore")
    assert_true(step["ok"] is False, "the launch-failed step must be recorded as failed")
    assert_true(step["exit_code"] is None, f"a step that never ran must have no exit code, got {step['exit_code']}")
    assert_true("dotnet" in step["failure"], "the report must carry the failure reason")
    assert_true(report["environment"]["git_head"] is None, "an unusable git must degrade to a null git head")
    remove_temp_root(temp_root)


def invoke_gate_stripped_path(python: str, arguments: Sequence[str]) -> Tuple[str, int]:
    """Run the gate with an empty PATH so every step launch fails."""
    completed = subprocess.run(
        [python, str(GATE_PATH), *arguments],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
        env=dict(os.environ, PATH=""),
    )
    return (completed.stdout or "") + (completed.stderr or ""), completed.returncode


# An unwritable report is a visible error, not a crash that drowns the gate
# in a traceback or changes its verdict. The stripped PATH keeps every step
# unspawned so the case costs interpreter time only (no toolchain on CI).
def case_report_write_failure_is_visible_without_crashing_the_gate(python: str) -> None:
    temp_root = new_temp_root(prefix="gate-reportfail-")
    report_path = temp_root / "missing" / "report.json"
    try:
        output, exit_code = invoke_gate_stripped_path(python, ["--only", "csharp.tool-restore", "--report", str(report_path)])
    finally:
        remove_temp_root(temp_root)
    assert_exit_code(1, f"the step failure must set the verdict (got {exit_code}): {output}", exit_code)
    assert_true(
        "[gate] report FAILED:" in output,
        f"the console must report the unwritable report path: {output}",
    )
    assert_true(
        "program not found on PATH: 'dotnet'" in output,
        f"the step failure reason must stay visible: {output}",
    )
    assert_true("Traceback" not in output, f"a report write failure must not crash: {output}")


# A lane thread that dies without recording must fail the gate AND surface
# the belt's reason on the console, not only in the report JSON: the belt is
# itself a failure path. KeyboardInterrupt escapes the lane's ``except
# Exception`` guard, so the patched step reaches the belt unrecorded.
def case_lane_crash_surfaces_the_reason_in_console_and_report(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-lanecrash-")
    report_path = temp_root / "report.json"
    path_line = f'sys.path.insert(0, r"{scripts_source}")'
    driver = "\n".join(
        [
            "import sys",
            path_line,
            "import gate",
            "def crash(self, lane_name, step):",
            '    raise KeyboardInterrupt("lane died (fixture)")',
            "gate.Gate._run_step = crash",
            # The crash belt must hold on a scoped table too, so the scope
            # keeps the whole-tree ladder: a clean-tree C# diff would drop
            # the selected step before the lane could crash.
            "gate.scan_diff_scope = lambda base_sha: gate.DiffScope()",
            'sys.exit(gate.main(["--only", "csharp.tool-restore", "--report", sys.argv[1]]))',
        ]
    )
    write_fixture_file(temp_root, "lane-crash-driver.py", driver + "\n")
    try:
        completed = subprocess.run(
            [python, str(temp_root / "lane-crash-driver.py"), str(report_path)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(1, "a crashed lane must fail the gate", completed.returncode)
        assert_true(
            "[gate] FAIL csharp.tool-restore" in output,
            f"the console must carry the belt's FAIL line, got: {output}",
        )
        assert_true(
            "no result recorded" in output,
            f"the console must carry the belt's failure reason, got: {output}",
        )
        # The restore brings its SDK check, and the belt records both steps the dead lane never ran.
        assert_true(
            "failed: 2 of 2 step" in output,
            f"the summary must count the belt records, got: {output}",
        )
        report = json.loads(report_path.read_text(encoding="utf-8"))
        step = report["steps"][0]
        assert_true(step["ok"] is False, "the belt-recorded step must be failed in the report")
        assert_true(
            "no result recorded" in step["failure"],
            f"the report must carry the belt's failure reason, got: {step['failure']}",
        )
        assert_true(report["passed"] is False, "the report verdict must be failed")
    finally:
        remove_temp_root(temp_root)


# A step inherits nothing from the gate's stdin. A tool that reads stdin, such
# as grep with no file, must end even when the caller's stdin stays open, as
# in an agent shell or a terminal (#253).
def case_a_step_never_waits_on_the_gates_stdin(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-stdin-")
    path_line = f'sys.path.insert(0, r"{scripts_source}")'
    driver = "\n".join(
        [
            "import sys",
            path_line,
            "import gate",
            'step = gate.Step("fixture.stdin", "reads stdin", (sys.executable, "-c", "import sys; sys.stdin.read()"))',
            'result = gate.Gate((("fixture", (step,)),), None)._run_step("fixture", step)',
            "sys.exit(0 if result.ok else 1)",
        ]
    )
    write_fixture_file(temp_root, "stdin-driver.py", driver + "\n")
    process = subprocess.Popen(
        [python, str(temp_root / "stdin-driver.py")],
        stdin=subprocess.PIPE,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
    )
    try:
        # The driver's stdin pipe stays open: only a step with its own closed stdin can end.
        try:
            process.wait(timeout=30)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
            assert_true(False, "a step that reads stdin waited on the gate's open stdin")
            return
        output = process.stdout.read() if process.stdout else b""
        assert_exit_code(0, f"the stdin step must pass: {output!r}", process.returncode)
    finally:
        if process.stdin:
            process.stdin.close()
        if process.stdout:
            process.stdout.close()
        remove_temp_root(temp_root)


def _assert_process_terminated(pid: int, label: str) -> None:
    assert_true(
        process_tree.wait_for_process_exit(pid, timeout_seconds=2.0),
        f"{label} (pid {pid}) stayed alive after the step ended",
    )


# A hung grandchild holding stdout open must not keep the gate waiting past the
# step's time limit; the whole process tree must stop and fail clearly (#257).
def case_a_step_stops_a_hung_grandchild_at_its_time_limit(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-timeout-")
    pid_path = temp_root / "grandchild.pid"
    report_path = temp_root / "report.json"
    grandchild_path = temp_root / "grandchild.py"
    child_path = temp_root / "child.py"
    driver_path = temp_root / "timeout-driver.py"
    write_fixture_file(
        temp_root,
        "grandchild.py",
        "\n".join(
            [
                "import os, pathlib, sys, time",
                "pathlib.Path(sys.argv[1]).write_text(str(os.getpid()), encoding='utf-8')",
                "print('grandchild-started', flush=True)",
                "time.sleep(60)",
            ]
        )
        + "\n",
    )
    write_fixture_file(
        temp_root,
        "child.py",
        "\n".join(
            [
                "import subprocess, sys",
                "subprocess.run([sys.executable, sys.argv[1], sys.argv[2]], check=False)",
            ]
        )
        + "\n",
    )
    step_timeout = 3.5 if os.name == "nt" else 1.5
    driver = "\n".join(
        [
            "import pathlib, sys",
            f"sys.path.insert(0, {str(scripts_source)!r})",
            "import gate, process_tree",
            "process_tree.STOP_GRACE_SECONDS = 0.3",
            f"step = gate.Step('fixture.hung', 'hung grandchild', (sys.executable, {str(child_path)!r}, {str(grandchild_path)!r}, {str(pid_path)!r}), timeout_seconds={step_timeout!r})",
            f"sys.exit(gate.Gate((('fixture', (step,)),), pathlib.Path({str(report_path)!r})).run())",
        ]
    )
    write_fixture_file(temp_root, "timeout-driver.py", driver + "\n")
    started = time.monotonic()
    try:
        completed = subprocess.run(
            [python, str(driver_path)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
            timeout=25,
        )
        elapsed = time.monotonic() - started
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(1, f"a timed-out step must fail the gate: {output}", completed.returncode)
        assert_true(elapsed < 20.0, f"the timed-out step waited too long ({elapsed:.2f}s): {output}")
        assert_true(
            "[gate] FAIL fixture.hung" in output,
            f"the console must name the timed-out step, got: {output}",
        )
        expected_timeout = f"step fixture.hung timed out after {step_timeout:g}s"
        assert_true(
            expected_timeout in output,
            f"the console must report the timeout limit, got: {output}",
        )
        assert_true(
            "grandchild-started" in output,
            f"the partial output from the hung grandchild must be kept, got: {output}",
        )
        report = json.loads(report_path.read_text(encoding="utf-8"))
        assert_true(report["passed"] is False, "the report must record the gate failure")
        step = report["steps"][0]
        assert_true(step["ok"] is False, "the timed-out step must be recorded as failed")
        assert_true(step["exit_code"] is None, f"a timed-out step must have no exit code, got {step['exit_code']}")
        assert_true(
            expected_timeout in step["failure"],
            f"the report failure must name the step and limit, got: {step['failure']}",
        )
        assert_true(pid_path.is_file(), "the grandchild fixture must have started before the timeout")
        _assert_process_terminated(int(pid_path.read_text(encoding="utf-8").strip()), "hung grandchild")
    finally:
        remove_temp_root(temp_root)


# On POSIX, a direct child may exit 0 immediately while an orphaned grandchild
# ignores SIGTERM and holds stdout open; killpg must still escalate to SIGKILL.
# On Windows, verify a two-level nested tree stops via taskkill /T (#257).
def case_a_step_stops_an_orphaned_or_sigterm_ignoring_grandchild(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-orphan-")
    pid_path = temp_root / "grandchild.pid"
    grandchild_path = temp_root / "grandchild.py"
    child_path = temp_root / "child.py"
    driver_path = temp_root / "orphan-driver.py"
    grandchild_lines = [
        "import os, pathlib, signal, sys, time",
        "if hasattr(signal, 'SIGTERM'):",
        "    signal.signal(signal.SIGTERM, signal.SIG_IGN)",
        "pathlib.Path(sys.argv[1]).write_text(str(os.getpid()), encoding='utf-8')",
        "print('orphan-started', flush=True)",
        "time.sleep(60)",
    ]
    write_fixture_file(temp_root, "grandchild.py", "\n".join(grandchild_lines) + "\n")
    if os.name == "nt":
        child_lines = [
            "import subprocess, sys",
            "subprocess.run([sys.executable, '-c', 'import subprocess, sys; subprocess.run([sys.executable, sys.argv[1], sys.argv[2]], check=False)', sys.argv[1], sys.argv[2]], check=False)",
        ]
    else:
        # Exit 0 right after spawning the grandchild so the leader is already gone at timeout.
        child_lines = [
            "import subprocess, sys",
            "subprocess.Popen([sys.executable, sys.argv[1], sys.argv[2]])",
        ]
    write_fixture_file(temp_root, "child.py", "\n".join(child_lines) + "\n")
    step_timeout = 4.0 if os.name == "nt" else 1.2
    driver = "\n".join(
        [
            "import sys",
            f"sys.path.insert(0, {str(scripts_source)!r})",
            "import gate, process_tree",
            "process_tree.STOP_GRACE_SECONDS = 0.3",
            f"step = gate.Step('fixture.orphan', 'orphan grandchild', (sys.executable, {str(child_path)!r}, {str(grandchild_path)!r}, {str(pid_path)!r}), timeout_seconds={step_timeout!r})",
            "sys.exit(gate.Gate((('fixture', (step,)),), None).run())",
        ]
    )
    write_fixture_file(temp_root, "orphan-driver.py", driver + "\n")
    started = time.monotonic()
    try:
        completed = subprocess.run(
            [python, str(driver_path)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
            timeout=25,
        )
        elapsed = time.monotonic() - started
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(1, f"a timed-out orphan step must fail the gate: {output}", completed.returncode)
        assert_true(elapsed < 20.0, f"the timed-out orphan step waited too long ({elapsed:.2f}s): {output}")
        expected_timeout = f"step fixture.orphan timed out after {step_timeout:g}s"
        assert_true(
            expected_timeout in output,
            f"the console must report the orphan timeout, got: {output}",
        )
        assert_true(
            "orphan-started" in output,
            f"the orphan grandchild output must be preserved, got: {output}",
        )
        assert_true(pid_path.is_file(), "the orphan grandchild must have started before the timeout")
        _assert_process_terminated(int(pid_path.read_text(encoding="utf-8").strip()), "orphaned grandchild")
    finally:
        remove_temp_root(temp_root)


# Ctrl+C (SIGINT) on the gate must stop active session-isolated step trees and
# keep queued steps in the same lane from starting (#257).
def case_ctrl_c_stops_active_steps_and_prevents_later_steps(python: str) -> None:
    if os.name == "nt":
        return
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-sigint-")
    pid_path = temp_root / "grandchild.pid"
    second_marker = temp_root / "second-ran.txt"
    grandchild_path = temp_root / "grandchild.py"
    child_path = temp_root / "child.py"
    driver_path = temp_root / "sigint-driver.py"
    write_fixture_file(
        temp_root,
        "grandchild.py",
        "\n".join(
            [
                "import os, pathlib, sys, time",
                "pathlib.Path(sys.argv[1]).write_text(str(os.getpid()), encoding='utf-8')",
                "time.sleep(60)",
            ]
        )
        + "\n",
    )
    write_fixture_file(
        temp_root,
        "child.py",
        "\n".join(
            [
                "import subprocess, sys",
                "subprocess.run([sys.executable, sys.argv[1], sys.argv[2]], check=False)",
            ]
        )
        + "\n",
    )
    second_code = f"import pathlib; pathlib.Path({str(second_marker)!r}).write_text('ran', encoding='utf-8')"
    driver = "\n".join(
        [
            "import sys",
            f"sys.path.insert(0, {str(scripts_source)!r})",
            "import gate",
            f"first = gate.Step('fixture.first', 'long step', (sys.executable, {str(child_path)!r}, {str(grandchild_path)!r}, {str(pid_path)!r}), timeout_seconds=60.0)",
            f"second = gate.Step('fixture.second', 'queued step', (sys.executable, '-c', {second_code!r}), ('fixture.first',), timeout_seconds=10.0)",
            "try:",
            "    gate.Gate((('fixture', (first, second)),), None).run()",
            "except KeyboardInterrupt:",
            "    sys.exit(130)",
        ]
    )
    write_fixture_file(temp_root, "sigint-driver.py", driver + "\n")
    process = subprocess.Popen(
        [python, str(driver_path)],
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    try:
        deadline = time.monotonic() + 10.0
        while not pid_path.is_file() or not pid_path.read_text(encoding="utf-8").strip():
            if process.poll() is not None:
                output = process.stdout.read() if process.stdout else ""
                assert_true(False, f"the Ctrl+C driver exited early ({process.returncode}): {output}")
            assert_true(time.monotonic() < deadline, "the Ctrl+C fixture grandchild never started")
            time.sleep(0.05)
        grandchild_pid = int(pid_path.read_text(encoding="utf-8").strip())
        started = time.monotonic()
        process.send_signal(signal.SIGINT)
        output, _ = process.communicate(timeout=10.0)
        elapsed = time.monotonic() - started
        assert_exit_code(130, f"Ctrl+C must abort the gate with KeyboardInterrupt: {output}", process.returncode)
        assert_true(elapsed < 5.0, f"Ctrl+C took too long to stop the active step ({elapsed:.2f}s): {output}")
        _assert_process_terminated(grandchild_pid, "interrupted grandchild")
        assert_true(not second_marker.exists(), "a queued step in the same lane must not start after Ctrl+C")
    finally:
        if process.poll() is None:
            process.kill()
            process.wait()
        if process.stdout:
            process.stdout.close()
        remove_temp_root(temp_root)


# Ctrl+C on the gate sends SIGTERM first with grace so a supervisor step using
# unity_helpers_source_checks.run_timed stops its nested session before exit (#257).
def case_ctrl_c_stops_a_nested_run_timed_session(python: str) -> None:
    if os.name == "nt":
        return
    scripts_source = TESTS_DIR.parent
    checks_dir = REPO_ROOT / ".github" / "checks"
    temp_root = new_temp_root(prefix="gate-sigint-nested-")
    pid_path = temp_root / "grandchild.pid"
    grandchild_path = temp_root / "grandchild.py"
    child_path = temp_root / "child.py"
    supervisor_path = temp_root / "supervisor.py"
    driver_path = temp_root / "sigint-nested-driver.py"
    write_fixture_file(
        temp_root,
        "grandchild.py",
        "\n".join(
            [
                "import os, pathlib, sys, time",
                "pathlib.Path(sys.argv[1]).write_text(str(os.getpid()), encoding='utf-8')",
                "time.sleep(60)",
            ]
        )
        + "\n",
    )
    write_fixture_file(
        temp_root,
        "child.py",
        "\n".join(
            [
                "import subprocess, sys",
                "subprocess.run([sys.executable, sys.argv[1], sys.argv[2]], check=False)",
            ]
        )
        + "\n",
    )
    write_fixture_file(
        temp_root,
        "supervisor.py",
        "\n".join(
            [
                "import sys",
                f"sys.path.insert(0, {str(checks_dir)!r})",
                "import unity_helpers_source_checks as sc",
                f"sc.run_timed([sys.executable, {str(child_path)!r}, {str(grandchild_path)!r}, {str(pid_path)!r}], check=True, timeout=60.0)",
            ]
        )
        + "\n",
    )
    driver = "\n".join(
        [
            "import sys",
            f"sys.path.insert(0, {str(scripts_source)!r})",
            "import gate",
            f"step = gate.Step('fixture.nested', 'nested session step', (sys.executable, {str(supervisor_path)!r}), timeout_seconds=60.0)",
            "try:",
            "    gate.Gate((('fixture', (step,)),), None).run()",
            "except KeyboardInterrupt:",
            "    sys.exit(130)",
        ]
    )
    write_fixture_file(temp_root, "sigint-nested-driver.py", driver + "\n")
    process = subprocess.Popen(
        [python, str(driver_path)],
        stdin=subprocess.DEVNULL,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        text=True,
        encoding="utf-8",
        errors="replace",
    )
    try:
        deadline = time.monotonic() + 10.0
        while not pid_path.is_file() or not pid_path.read_text(encoding="utf-8").strip():
            if process.poll() is not None:
                output = process.stdout.read() if process.stdout else ""
                assert_true(False, f"the nested Ctrl+C driver exited early ({process.returncode}): {output}")
            assert_true(time.monotonic() < deadline, "the nested Ctrl+C grandchild never started")
            time.sleep(0.05)
        grandchild_pid = int(pid_path.read_text(encoding="utf-8").strip())
        started = time.monotonic()
        process.send_signal(signal.SIGINT)
        output, _ = process.communicate(timeout=10.0)
        elapsed = time.monotonic() - started
        assert_exit_code(130, f"Ctrl+C must abort the nested gate step: {output}", process.returncode)
        assert_true(elapsed < 5.0, f"Ctrl+C took too long to stop the nested session ({elapsed:.2f}s): {output}")
        _assert_process_terminated(grandchild_pid, "nested run_timed grandchild")
    finally:
        if process.poll() is None:
            process.kill()
            process.wait()
        if process.stdout:
            process.stdout.close()
        remove_temp_root(temp_root)


def run_gate_driver(python: str, statements: List[str]) -> Tuple[str, int]:
    """Run a driver that imports the gate module and executes the given statements.

    The generated driver inserts the scripts directory on ``sys.path`` so the
    gate's internals are reachable in-process; the driver's JSON stdout is the
    case's evidence, and no toolchain beyond the interpreter is touched.
    """
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-scope-")
    path_line = f'sys.path.insert(0, r"{scripts_source}")'
    driver = "\n".join(["import sys, json", path_line, "import gate", *statements])
    driver_path = temp_root / "scope-driver.py"
    write_fixture_file(temp_root, "scope-driver.py", driver + "\n")
    try:
        completed = subprocess.run(
            [python, str(driver_path)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        return output, completed.returncode
    finally:
        remove_temp_root(temp_root)


def case_scoped_lane_table_rewrites_the_lint_steps(python: str) -> None:
    output, exit_code = run_gate_driver(
        python,
        [
            'scoped = gate.scoped_lanes(gate.DiffScope(changed_csharp=("Runtime/A.cs", "Runtime/B.cs")))',
            "steps = {step.name: list(step.args) for _, lane in scoped for step in lane}",
            "static = {step.name: list(step.args) for _, lane in gate.LANES for step in lane}",
            'print(json.dumps({"lints": {name: steps[name] for name in gate.CSHARP_LINT_STEPS}, "restore": steps["csharp.tool-restore"] == static["csharp.tool-restore"], "format": steps["csharp.format"] == static["csharp.format"], "suite": steps["tests.self-tests"] == static["tests.self-tests"], "total": len(steps), "static_total": len(static)}))',
        ],
    )
    assert_exit_code(0, f"the driver must succeed (got {exit_code}): {output}", exit_code)
    result = json.loads(output)
    for name, args in result["lints"].items():
        assert_true(
            args[-3:] == ["--paths", "Runtime/A.cs", "Runtime/B.cs"],
            f"the {name} step must scan exactly the changed files, got {args}",
        )
    assert_true(result["restore"] is True, "the tool-restore step must stay whole-tree")
    assert_true(result["format"] is True, "the format step must stay whole-tree")
    assert_true(result["suite"] is True, "an unset self-test selection must keep the full suite")
    assert_true(result["total"] == result["static_total"], "scoping must not drop steps when C# changed")


def case_scoped_lane_table_drops_the_csharp_lane_when_no_csharp_changed(python: str) -> None:
    output, exit_code = run_gate_driver(
        python,
        [
            "scoped = gate.scoped_lanes(gate.DiffScope(changed_csharp=()))",
            "steps = [step.name for _, lane in scoped for step in lane]",
            "assert not next(step.after for _, lane in scoped for step in lane if step.name == 'harness.captures')",
            "dropped = [name for name in ['csharp.sdk', 'csharp.tool-restore', 'csharp.format', *gate.CSHARP_LINT_STEPS] if name not in steps]",
            'print(json.dumps({"steps": steps, "dropped": dropped, "lanes": [name for name, _ in scoped]}))',
        ],
    )
    assert_exit_code(0, f"the driver must succeed (got {exit_code}): {output}", exit_code)
    result = json.loads(output)
    assert_true(
        sorted(result["dropped"])
        == [
            "csharp.allocation-counters",
            "csharp.atomic-state",
            "csharp.enum-defaults",
            "csharp.format",
            "csharp.null-assertions",
            "csharp.sdk",
            "csharp.tool-restore",
            "csharp.usings",
        ],
        f"the whole C# lane must be scoped out, got {result['dropped']}",
    )
    assert_true("csharp" not in result["lanes"], "the emptied C# lane must leave the table")
    assert_true("tests.self-tests" in result["steps"], "the suite must stay")


def case_scoped_lane_table_drops_the_unaffected_steps_and_remaps_dependencies(python: str) -> None:
    output, exit_code = run_gate_driver(
        python,
        [
            "scoped = gate.scoped_lanes(gate.DiffScope(markdown_changed=False, documentation_changed=False, package_changed=False, self_tests_run=False))",
            "steps = [step.name for _, lane in scoped for step in lane]",
            "after = {step.name: list(step.after) for _, lane in scoped for step in lane}",
            'print(json.dumps({"steps": steps, "after": after, "lanes": [name for name, _ in scoped]}))',
        ],
    )
    assert_exit_code(0, f"the driver must succeed (got {exit_code}): {output}", exit_code)
    result = json.loads(output)
    for dropped in ("markdown.format", "markdown.changelog", "pack.npm-pack", "tests.self-tests"):
        assert_true(dropped not in result["steps"], f"{dropped} must be scoped out, got {result['steps']}")
    assert_true("csharp.format" in result["steps"], "an untouched C# lane must stay whole-tree")
    assert_true(
        result["after"]["harness.skills-index"] == [],
        f"the skills index must not wait on the dropped formatter, got {result['after']['harness.skills-index']}",
    )
    for lane in ("markdown", "tests", "pack"):
        assert_true(lane not in result["lanes"], f"the emptied {lane} lane must leave the table")


def case_scoped_lane_table_scopes_the_suite_selection(python: str) -> None:
    output, exit_code = run_gate_driver(
        python,
        [
            "scoped = gate.scoped_lanes(gate.DiffScope(self_test_selection=('test_fast_check.py', 'test_gate.py')))",
            "steps = {step.name: list(step.args) for _, lane in scoped for step in lane}",
            "timeouts = {step.name: step.timeout_seconds for _, lane in scoped for step in lane}",
            "static = {step.name: list(step.args) for _, lane in gate.LANES for step in lane}",
            'print(json.dumps({"suite": steps["tests.self-tests"], "suite_timeout": timeouts["tests.self-tests"], "long_timeout": gate.LONG_STEP_TIMEOUT_SECONDS, "unchanged": sum(1 for name in static if name != "tests.self-tests" and steps[name] == static[name]), "static_total": len(static)}))',
        ],
    )
    assert_exit_code(0, f"the driver must succeed (got {exit_code}): {output}", exit_code)
    result = json.loads(output)
    suite = result["suite"]
    assert_true(
        suite[-2:] == ["--names", "test_fast_check.py,test_gate.py"],
        f"the suite must run the selected files, got {suite}",
    )
    assert_true(
        result["suite_timeout"] == result["long_timeout"],
        f"rewriting step args must preserve its timeout_seconds, got {result['suite_timeout']} vs {result['long_timeout']}",
    )
    assert_true(
        result["unchanged"] == result["static_total"] - 1,
        "a selection must touch only the suite step",
    )


def case_scoped_lane_table_keeps_whole_tree_without_a_base(python: str) -> None:
    output, exit_code = run_gate_driver(
        python,
        [
            "scoped = gate.scoped_lanes(gate.DiffScope())",
            'same = [(name, [(step.name, list(step.args)) for step in lane]) for name, lane in scoped] == [(name, [(step.name, list(step.args)) for step in lane]) for name, lane in gate.LANES]',
            'print(json.dumps({"same": same}))',
        ],
    )
    assert_exit_code(0, f"the driver must succeed (got {exit_code}): {output}", exit_code)
    assert_true(json.loads(output)["same"] is True, "a missing base must keep the whole-tree ladder byte for byte")


def case_formatter_only_gets_regular_files() -> None:
    from unittest.mock import patch

    import csharp_format

    temp = new_temp_root(prefix="gate-format-")
    try:
        repo = temp / "repo"
        repo.mkdir()
        git = ["git", "-C", str(repo)]
        subprocess.run([*git, "init", "-q"], check=True)
        write_fixture_file(repo, ".gitignore", "ignored/\n")
        write_fixture_file(repo, "Runtime/Core/A.cs", "class A { }\n")
        write_fixture_file(repo, "Missing.cs", "class Missing { }\n")
        write_fixture_file(repo, "Linked/D.cs", "class D { }\n")
        subprocess.run([*git, "add", "-A"], check=True)
        (repo / "Missing.cs").unlink()
        outside = temp / "outside"
        (repo / "Linked").rename(outside)
        try:
            (repo / "Linked").symlink_to(outside, target_is_directory=True)
            (repo / "Runtime/LinkFile.cs").symlink_to(outside / "D.cs")
            (repo / "Runtime/Linked").symlink_to(outside, target_is_directory=True)
        except OSError:
            if os.name != "nt":
                raise
            if not (repo / "Linked").exists():
                import _winapi

                _winapi.CreateJunction(str(outside), str(repo / "Linked"))
        write_fixture_file(repo, "ignored/C.cs", "class C { }\n")
        write_fixture_file(repo, "notes.md", "# Notes\n")
        expected = ["Runtime/Core/A.cs", "Build/Directory.Build.props", "Top.cs", "-flag.cs", "@group.cs"]
        expected.extend(f"Upper/B.{ext}" for ext in ("CS", "CSX", "CSPROJ", "PROPS", "TARGETS", "XML", "CONFIG", "SLNX", "XAML", "AXAML"))
        if os.name != "nt":
            expected.append("Odd\\Folder/F.cs")
        for name in expected:
            (repo / name).parent.mkdir(parents=True, exist_ok=True)
            (repo / name).touch()
        # Use git for the listing and replace just the tool, so this runs without an SDK.
        with patch.object(csharp_format, "subprocess", wraps=subprocess) as tool:
            tool.run.return_value = subprocess.CompletedProcess([], 0)
            assert_exit_code(0, "format failed", csharp_format.main(repo))
            wanted = [*csharp_format.FORMAT, *("./" + path for path in sorted(expected))]
            tool.run.assert_called_once_with(wanted, cwd=repo, check=False)
            tool.run.reset_mock()
            with patch.object(csharp_format, "listed_files", return_value=[]):
                assert_exit_code(0, "an empty listing requires no writes", csharp_format.main(repo))
            with patch.object(csharp_format, "listed_files", return_value=None):
                assert_true(csharp_format.main(repo) != 0, "a failed listing must never fall back to a directory")
            tool.run.assert_not_called()
            with patch.object(csharp_format, "listed_files", return_value=["Top.cs"] * 4000):
                tool.run.return_value = subprocess.CompletedProcess([], 7)
                assert_exit_code(7, "the first batch error must stop formatting", csharp_format.main(repo))
                tool.run.assert_called_once()
    finally:
        remove_temp_root(temp)


def case_formatter_splits_long_commands() -> None:
    import csharp_format

    paths = [f"space {i}/\U0001F3B5.cs" for i in range(4000)]
    groups = list(csharp_format.batches(paths))
    assert_true(len(groups) > 1, "the command exceeds the Windows limit")
    assert_true([arg for group in groups for arg in group] == ["./" + path for path in paths], "batching lost files")
    for group in groups:
        size = len(subprocess.list2cmdline(group).encode("utf-16-le")) // 2
        assert_true(size <= csharp_format.ARGUMENT_LIMIT, f"batch used {size} UTF-16 units")


def case_changed_paths_propagate_either_worker_failure() -> None:
    import threading
    from unittest.mock import patch

    import harness_scope

    barrier = threading.Barrier(2, timeout=10)

    def empty(*_args: object) -> List[str]:
        barrier.wait()
        return []

    def crash(*_args: object) -> List[str]:
        barrier.wait()
        raise ValueError("worker failed")

    for committed, working in ((empty, empty), (crash, empty), (empty, crash)):
        with patch.object(harness_scope, "committed_changed_files", committed), patch.object(harness_scope, "working_tree_changed_files", working):
            expected = committed is crash or working is crash
            try:
                paths = harness_scope.changed_files(REPO_ROOT, "HEAD")
            except ValueError as error:
                assert_true(expected and str(error) == "worker failed", str(error))
            else:
                assert_true(not expected and paths == [], "only a successful scan may return an empty list")


def case_scope_keeps_git_filenames(python: str) -> None:
    from unittest.mock import patch

    import gate
    import harness_scope

    repo = new_temp_root(prefix="gate-names-")
    try:
        git = ["git", "-C", str(repo), "-c", "user.email=agent@example.com", "-c", "user.name=Agent"]
        subprocess.run([*git, "init", "-q"], check=True)
        subprocess.run([*git, "config", "core.quotePath", "true"], check=True)
        subprocess.run([*git, "commit", "-q", "--allow-empty", "-m", "base"], check=True)
        output, status = run_gate_driver(
            python, [f"gate.REPO_ROOT = __import__('pathlib').Path({str(repo)!r})", 'gate.scan_diff_scope("absent-base")']
        )
        assert_true(status != 0 and "git diff" in output, f"a failed diff must stop the gate: {status} {output}")
        old = "Build/Café.PROPS"
        new = "Build/音源.targets"
        write_fixture_file(repo, old, "<Project />\n")
        with patch.object(gate, "REPO_ROOT", repo):
            scope = gate.scan_diff_scope("HEAD")
            steps = {step.name for _, lane in gate.scoped_lanes(scope) for step in lane}
            assert_true({"csharp.sdk", "csharp.tool-restore", "csharp.format"} <= steps, f"untracked props must reach CSharpier: {steps}")
            assert_true(steps.isdisjoint(gate.CSHARP_LINT_STEPS), f"props must not run C# source lints: {steps}")
            subprocess.run([*git, "add", "-A"], check=True)
            assert_true(gate.scan_diff_scope("HEAD").format_changed, "staged Unicode props")
            subprocess.run([*git, "commit", "-q", "-m", "add"], check=True)
            assert_true(gate.scan_diff_scope("HEAD^").format_changed, "committed Unicode props")
            subprocess.run([*git, "mv", old, new], check=True)
            assert_true(set(harness_scope.working_tree_changed_files(repo)) == {old, new}, "both sides of a rename")
            assert_true(gate.scan_diff_scope("HEAD").format_changed, "renamed Unicode project")
        write_fixture_file(repo, ".prettierignore", "ignored/\n")
        for name in ("Manual page.md", "Guide,one.md", "音源.md"):
            write_fixture_file(repo, name, "# Guide\n")
            assert_true(harness_scope.markdown_check_files([name], repo) == "all", "keep the CI argument one plain token")
    finally:
        remove_temp_root(repo)


def case_formatter_skips_nested_links(python: str) -> None:
    # Run the actual gate command where the pinned tool is installed. CI also runs
    # the file selection tests without requiring a .NET SDK in the harness job.
    import shutil

    if not shutil.which("dotnet") or subprocess.run(
        ["dotnet", "tool", "run", "csharpier", "--", "--version"], cwd=REPO_ROOT, capture_output=True
    ).returncode:
        print("    SKIP: local CSharpier is unavailable.")
        return
    temp = new_temp_root(prefix="gate-links-")
    repo = temp / "checkout"
    try:
        runtime = repo / "Runtime"
        runtime.mkdir(parents=True)
        outside = temp / "outside"
        outside.mkdir()
        source = b"class   Sample{ int   X; }"
        targets = [outside / "O.cs", outside / "P.cs"]
        for target in targets:
            target.write_bytes(source)
        neighbor = runtime / "Sample.cs"
        neighbor.write_bytes(source)
        try:
            (runtime / "Linked").symlink_to(outside, target_is_directory=True)
        except OSError:
            if os.name != "nt":
                raise
            import _winapi

            _winapi.CreateJunction(str(outside), str(runtime / "Linked"))
        try:
            (runtime / "LinkFile.cs").symlink_to(targets[1])
        except OSError:
            if os.name != "nt":
                raise
        shutil.copytree(REPO_ROOT / ".config", repo / ".config")
        shutil.copytree(REPO_ROOT / "scripts", repo / "scripts", ignore=shutil.ignore_patterns("*~", "tests", "__pycache__"))
        subprocess.run(["git", "init", "-q", str(repo)], check=True)
        output, exit_code = run_gate_driver(
            python,
            [
                f"gate.REPO_ROOT = __import__('pathlib').Path({str(repo)!r})",
                'scope = gate.scan_diff_scope("")',
                'print(json.dumps(next(s.args for _, lane in gate.scoped_lanes(scope) for s in lane if s.name == "csharp.format")))',
            ],
        )
        assert_exit_code(0, output, exit_code)
        result = subprocess.run(json.loads(output), cwd=repo, capture_output=True, text=True)
        assert_exit_code(0, result.stdout + result.stderr, result.returncode)
        assert_true(neighbor.read_bytes() != source, "a regular neighbor must be formatted")
        touched = [path.name for path in targets if path.read_bytes() != source]
        assert_true(not touched, f"the formatter wrote through links to {touched}")
    finally:
        remove_temp_root(temp)


def case_package_paths_changed_matches_only_the_payload(python: str) -> None:
    output, exit_code = run_gate_driver(
        python,
        [
            "globs = ['Runtime', 'Runtime.meta', 'CHANGELOG.md', 'CHANGELOG.md.meta', 'README.md.meta', 'LICENSE.meta', 'package.json.meta']",
            "cases = {",
            "    'package.json': True,",
            "    'package-lock.json': True,",
            "    'CHANGELOG.md': True,",
            "    'CHANGELOG.md.meta': True,",
            "    'LICENSE': True,",
            "    'license.meta': True,",
            "    'Editor/DxAudio/Asset.cs': False,",
            "    'Editor.meta': False,",
            "    'Runtime/x': True,",
            "    'scripts/gate.py': False,",
            "    'docs/index.md': False,",
            "    '.llm/context.md': False,",
            "    'NOTES/readme.txt': False,",
            "}",
            "results = {path: gate.package_paths_changed([path], globs) for path, expected in cases.items()}",
            "wrong = [path for path, expected in cases.items() if results[path] != expected]",
            "manifest = json.loads((gate.REPO_ROOT / 'package.json').read_text(encoding='utf-8'))",
            'print(json.dumps({"wrong": wrong, "globs": list(gate._packaged_globs()), "manifest_files": manifest["files"]}))',
        ],
    )
    assert_exit_code(0, f"the driver must succeed (got {exit_code}): {output}", exit_code)
    result = json.loads(output)
    assert_true(result["wrong"] == [], f"the payload predicate must match exactly the packaged surface, got {result['wrong']}")
    assert_true(
        result["globs"] == result["manifest_files"],
        f"the packaged globs must be read from the manifest, got {result['globs']} vs {result['manifest_files']}",
    )


def case_execution_scopes_the_lint_steps_to_the_scanned_diff(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-scopeexec-")
    path_line = f'sys.path.insert(0, r"{scripts_source}")'
    changed = "Runtime/Core/SfxVoiceArbiter.cs"
    driver = "\n".join(
        [
            "import sys",
            path_line,
            "import gate",
            f'gate.scan_diff_scope = lambda base_sha: gate.DiffScope(changed_csharp=("{changed}",))',
            'sys.exit(gate.main(["--only", "csharp.null-assertions"]))',
        ]
    )
    write_fixture_file(temp_root, "scope-exec-driver.py", driver + "\n")
    try:
        completed = subprocess.run(
            [python, str(temp_root / "scope-exec-driver.py")],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(0, f"the scoped lint run must pass: {output}", completed.returncode)
        assert_true(
            "csharp lints: scoped to 1 changed file(s)" in output,
            f"the console must announce the scoped scan, got: {output}",
        )
        assert_true("[gate] ok   csharp.null-assertions" in output, f"the scoped step must run and pass, got: {output}")
    finally:
        remove_temp_root(temp_root)


def case_execution_skips_the_lint_steps_when_no_csharp_changed(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-scopeskip-")
    path_line = f'sys.path.insert(0, r"{scripts_source}")'
    driver = "\n".join(
        [
            "import sys",
            path_line,
            "import gate",
            "gate.scan_diff_scope = lambda base_sha: gate.DiffScope(changed_csharp=())",
            'sys.exit(gate.main(["--only", "csharp.null-assertions"]))',
        ]
    )
    write_fixture_file(temp_root, "scope-skip-driver.py", driver + "\n")
    try:
        completed = subprocess.run(
            [python, str(temp_root / "scope-skip-driver.py")],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(0, f"the skipped step must not fail the gate: {output}", completed.returncode)
        assert_true(
            "csharp lints: skipped, no C# changed" in output,
            f"the console must announce the skip, got: {output}",
        )
        assert_true("passed: 0 step(s)" in output, f"the summary must show the empty run, got: {output}")
    finally:
        remove_temp_root(temp_root)


def case_execution_skips_every_unaffected_step_when_the_diff_cannot_affect_them(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-scopenone-")
    path_line = f'sys.path.insert(0, r"{scripts_source}")'
    driver = "\n".join(
        [
            "import sys",
            path_line,
            "import gate",
            (
                "gate.scan_diff_scope = lambda base_sha: gate.DiffScope("
                'changed_csharp=(), markdown_changed=False, package_changed=False, self_tests_run=False)'
            ),
            'sys.exit(gate.main(["--only", "tests.self-tests"]))',
        ]
    )
    write_fixture_file(temp_root, "scope-none-driver.py", driver + "\n")
    try:
        completed = subprocess.run(
            [python, str(temp_root / "scope-none-driver.py")],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(0, f"the skipped suite must not fail the gate: {output}", completed.returncode)
        for line in (
            "csharp lints: skipped, no C# changed",
            "markdown format: skipped, no Markdown changed",
            "npm pack: skipped, packaged payload unchanged",
            "self-tests: skipped, no harness surface changed",
        ):
            assert_true(line in output, f"the console must announce '{line}', got: {output}")
        assert_true("passed: 0 step(s)" in output, f"the summary must show the empty run, got: {output}")
    finally:
        remove_temp_root(temp_root)


def case_execution_scopes_the_suite_to_the_selected_files(python: str) -> None:
    scripts_source = TESTS_DIR.parent
    temp_root = new_temp_root(prefix="gate-scopeselect-")
    path_line = f'sys.path.insert(0, r"{scripts_source}")'
    driver = "\n".join(
        [
            "import sys",
            path_line,
            "import gate",
            (
                "gate.scan_diff_scope = lambda base_sha: gate.DiffScope("
                'changed_csharp=(), markdown_changed=False, package_changed=False, '
                'self_test_selection=("test_env_local_precedence.py",))'
            ),
            'sys.exit(gate.main(["--only", "tests.self-tests"]))',
        ]
    )
    write_fixture_file(temp_root, "scope-select-driver.py", driver + "\n")
    try:
        completed = subprocess.run(
            [python, str(temp_root / "scope-select-driver.py")],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(0, f"the scoped suite run must pass: {output}", completed.returncode)
        assert_true(
            "self-tests: scoped to 1 file(s)" in output,
            f"the console must announce the scoped suite, got: {output}",
        )
        assert_true("[gate] ok   tests.self-tests" in output, f"the scoped suite must run and pass, got: {output}")
    finally:
        remove_temp_root(temp_root)


# The fast check runs a subset of the gate's ladder, so a step it plans must
# be a gate step running the same script (issue #37: the fast check launched
# scripts/lint_assembly_warnings.py, which the repository did not carry and
# the gate never ran). The same case proves no step of either driver launches
# a script that is absent from the checkout.
def case_fast_check_steps_run_the_gate_ladder(python: str) -> None:
    output, exit_code = run_gate_driver(
        python,
        [
            "import fast_check",
            "plan = fast_check.FastCheckPlan(",
            "    repo_root=gate.REPO_ROOT, base_sha='0' * 40, csharp=('Runtime/A.cs',), csharp_sources=True, markdown=('README.md',),",
            "    docs=True, harness=True, packaging=True, assembly_warnings=True, playmode_sources=True,"
            "    release_surface=True, line_endings=True,",
            "    self_tests_all=True, self_test_names=())",
            "quick, tests = fast_check.build_steps(plan)",
            "fast_steps = [*quick, *tests]",
            "gate_steps = [step for _, lane in gate.LANES for step in lane]",
            "scripts = lambda steps: sorted({a for step in steps for a in step.args if a.startswith('scripts/') and a.endswith('.py')})",
            "missing = sorted(set(scripts(fast_steps)) - set(scripts(gate_steps)))",
            "absent = sorted(name for name in set(scripts(fast_steps)) | set(scripts(gate_steps)) if not (gate.REPO_ROOT / name).is_file())",
            "order = {step.name: list(step.after) for step in fast_steps}",
            "gate_order = {step.name: list(step.after) for step in gate_steps}",
            'print(json.dumps({"missing": missing, "absent": absent, "fast": [step.name for step in fast_steps], "gate": scripts(gate_steps), "order": order, "gateOrder": gate_order}))',
        ],
    )
    assert_exit_code(0, f"the driver must succeed (got {exit_code}): {output}", exit_code)
    result = json.loads(output)
    assert_true(result["missing"] == [], f"every fast-check step must run on the gate ladder, missing: {result['missing']}")
    assert_true(result["absent"] == [], f"no step may launch a script absent from the checkout: {result['absent']}")
    assert_true("assembly.warnings" in result["fast"], "the assembly warning policy must run in the fast check")
    assert_true(
        "scripts/lint_assembly_warnings.py" in result["gate"],
        "the assembly warning policy must run in the gate",
    )
    # A lint that requires the generated policy fails a fresh checkout, so the
    # sync must run first and the lint must wait for it (issue #40).
    assert_true("assembly.policy" in result["fast"], "the fast check must write the compiler policy")
    assert_true(
        "scripts/sync_compiler_policy.py" in result["gate"],
        "the gate must write the compiler policy",
    )
    for order in ("order", "gateOrder"):
        after = result[order]["assembly.warnings"]
        assert_true(
            set(after) == {"assembly.policy", "csharp.format"},
            f"{order}: the policy lint must wait for the sync and CSharpier, got {after}",
        )
    # CSharpier fails without naming a stale SDK, so the fast check names it first (#244).
    assert_true(
        result["order"].get("csharp.format") == ["csharp.sdk"],
        f"the fast check's C# format must wait for the SDK check, got: {result['order'].get('csharp.format')}",
    )


def case_upstream_step_runs_every_ci_repository_policy(python: str) -> None:
    completed = subprocess.run(
        [python, "-B", "-m", "unittest", "test_unity_helpers_coverage.GateUpstreamParityTests"],
        cwd=str(REPO_ROOT / ".github" / "checks"),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
    assert_exit_code(0, f"the gate's upstream step must match CI's repository policies: {output}", completed.returncode)


def case_upstream_timed_subprocess_stops_hung_tree(python: str) -> None:
    completed = subprocess.run(
        [python, "-B", "-m", "unittest", "test_unity_helpers_coverage.TimedProcessTreeTests"],
        cwd=str(REPO_ROOT / ".github" / "checks"),
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
    assert_exit_code(0, f"upstream timed subprocesses must stop hung process trees: {output}", completed.returncode)


def main() -> int:
    print("== Gate plan self-tests ==")

    # The gate is typed Python executed through uv locally; the self-tests
    # only need a working interpreter because --plan executes nothing.
    python = find_python()

    # These cases temporarily replace process-wide module attributes. Keep the
    # empty and failing Git readers out of the filename and formatter probes.
    run_case("Format_OnlyRegularFiles", case_formatter_only_gets_regular_files)
    run_case("Scope_KeepsGitFilenames", lambda: case_scope_keeps_git_filenames(python))
    run_case("Scope_ConcurrentScansPropagateFailures", case_changed_paths_propagate_either_worker_failure)
    run_case("Only_ScopesFormatterDependencies", case_only_scopes_formatter_dependencies)

    run_cases([
        ("Plan_PrintsTheFullLaneTable", lambda: case_plan_prints_the_full_lane_table(python)),
        ("Plan_CarriesCommandsAndDependencies", lambda: case_plan_carries_commands_and_dependencies(python)),
        ("Plan_MarksTheDriftCheckAsAnEmptyOutputCheck", lambda: case_plan_marks_the_drift_check_as_an_empty_output_check(python)),
        ("Plan_ResolvesEveryProgram", lambda: case_plan_resolves_every_program(python)),
        ("Plan_RunsTheFastCheckSteps", lambda: case_fast_check_steps_run_the_gate_ladder(python)),
        ("Plan_UpstreamStepRunsEveryCiRepositoryPolicy", lambda: case_upstream_step_runs_every_ci_repository_policy(python)),
        ("Step_UpstreamTimedSubprocessStopsHungTree", lambda: case_upstream_timed_subprocess_stops_hung_tree(python)),
        ("Only_SelectsTheRequestedStepsWithDependencies", lambda: case_only_selects_the_requested_steps_with_dependencies(python)),
        ("Only_FailsOnUnknownStepNames", lambda: case_only_fails_on_unknown_step_names(python)),
        ("Plan_ExcludesTheUnitySuites", lambda: case_plan_excludes_the_unity_suites(python)),
        ("LaunchFailure_SurfacesTheReasonInConsoleAndReport", lambda: case_launch_failure_surfaces_the_reason_in_console_and_report(python)),
        ("ReportWriteFailure_IsVisibleWithoutCrashingTheGate", lambda: case_report_write_failure_is_visible_without_crashing_the_gate(python)),
        ("LaneCrash_SurfacesTheReasonInConsoleAndReport", lambda: case_lane_crash_surfaces_the_reason_in_console_and_report(python)),
        ("Step_NeverWaitsOnTheGatesStdin", lambda: case_a_step_never_waits_on_the_gates_stdin(python)),
        ("Step_StopsHungGrandchildAtItsTimeLimit", lambda: case_a_step_stops_a_hung_grandchild_at_its_time_limit(python)),
        ("Step_StopsOrphanedOrSigtermIgnoringGrandchild", lambda: case_a_step_stops_an_orphaned_or_sigterm_ignoring_grandchild(python)),
        ("Step_CtrlCStopsActiveStepsAndPreventsLaterSteps", lambda: case_ctrl_c_stops_active_steps_and_prevents_later_steps(python)),
        ("Step_CtrlCStopsNestedRunTimedSession", lambda: case_ctrl_c_stops_a_nested_run_timed_session(python)),
        ("ScopedLaneTable_RewritesTheLintSteps", lambda: case_scoped_lane_table_rewrites_the_lint_steps(python)),
        ("ScopedLaneTable_DropsTheCSharpLaneWhenNoCSharpChanged", lambda: case_scoped_lane_table_drops_the_csharp_lane_when_no_csharp_changed(python)),
        ("ScopedLaneTable_DropsTheUnaffectedStepsAndRemapsDependencies", lambda: case_scoped_lane_table_drops_the_unaffected_steps_and_remaps_dependencies(python)),
        ("ScopedLaneTable_ScopesTheSuiteSelection", lambda: case_scoped_lane_table_scopes_the_suite_selection(python)),
        ("ScopedLaneTable_KeepsWholeTreeWithoutABase", lambda: case_scoped_lane_table_keeps_whole_tree_without_a_base(python)),
        ("Format_SplitsLongCommands", case_formatter_splits_long_commands),
        ("Scope_FormatterSkipsNestedLinks", lambda: case_formatter_skips_nested_links(python)),
        ("PackagePathsChanged_MatchesOnlyThePayload", lambda: case_package_paths_changed_matches_only_the_payload(python)),
        ("Execution_ScopesTheLintStepsToTheScannedDiff", lambda: case_execution_scopes_the_lint_steps_to_the_scanned_diff(python)),
        ("Execution_SkipsTheLintStepsWhenNoCSharpChanged", lambda: case_execution_skips_the_lint_steps_when_no_csharp_changed(python)),
        ("Execution_SkipsEveryUnaffectedStepWhenTheDiffCannotAffectThem", lambda: case_execution_skips_every_unaffected_step_when_the_diff_cannot_affect_them(python)),
        ("Execution_ScopesTheSuiteToTheSelectedFiles", lambda: case_execution_scopes_the_suite_to_the_selected_files(python)),
    ])

    failures = failure_count()
    if failures > 0:
        print(f"gate self-tests: {failures} failed")
        return 1
    print("gate self-tests: all passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
