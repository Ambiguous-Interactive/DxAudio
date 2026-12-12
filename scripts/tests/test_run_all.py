#!/usr/bin/env python3
"""Runner contract self-tests (typed Python port of ``test-run-all.ps1``, issue #171).

The runner discovers ``test_*.py`` files, runs each in a child
interpreter, and fails safe on unknown names; these cases pin that
contract against sandbox trees with stub suites. The spawned-worker path
stays fail closed: a worker that cannot start records a failed result
and can never let the verdict report success.
"""

from __future__ import annotations

import os
import subprocess
import sys
from pathlib import Path
from typing import Dict, List, Sequence, Tuple

sys.dont_write_bytecode = True

from _test_helpers import (
    assert_exit_code,
    assert_true,
    failure_count,
    find_python,
    new_temp_root,
    remove_temp_root,
    run_case,
    write_fixture_file,
)

TESTS_DIR = Path(__file__).resolve().parent
RUNNER_SOURCE = TESTS_DIR / "run_all.py"
if str(TESTS_DIR.parent) not in sys.path:
    sys.path.insert(0, str(TESTS_DIR.parent))
import gate  # noqa: E402
import run_all  # noqa: E402


def new_runner_fixture() -> Path:
    """Copy the runner beside two stub suites, one passing and one failing."""
    root = new_temp_root(prefix="run-all-")
    tests_directory = root / "scripts" / "tests"
    tests_directory.mkdir(parents=True)
    (tests_directory / "run_all.py").write_text(RUNNER_SOURCE.read_text(encoding="utf-8"), encoding="utf-8")
    write_fixture_file(root, "scripts/tests/test_alpha_passes.py", "raise SystemExit(0)\n")
    write_fixture_file(root, "scripts/tests/test_zulu_fails.py", "raise SystemExit(1)\n")
    return root


def invoke_runner(root: Path, python: str, names: Sequence[str]) -> Tuple[str, int]:
    """Run the sandboxed runner with an optional name selection."""
    arguments = [str(root / "scripts" / "tests" / "run_all.py")]
    if names:
        arguments.extend(["--names", ",".join(names)])
    completed = subprocess.run(
        [python, *arguments],
        capture_output=True,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=False,
    )
    output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
    return output, completed.returncode


def case_names_run_only_the_selected_files(python: str) -> None:
    root = new_runner_fixture()
    try:
        output, exit_code = invoke_runner(root, python, ["test_alpha_passes.py"])
        assert_exit_code(0, "the passing selected suite should pass", exit_code)
        assert_true(
            "surface selection: 1 test file(s): test_alpha_passes.py" in output,
            f"the runner should report the selection, got: {output}",
        )
        assert_true(
            "all 1 test file(s) passed" in output,
            f"the runner should count only the selected file, got: {output}",
        )
        assert_true("test_zulu_fails" not in output, "the unselected failing suite must not run")
    finally:
        remove_temp_root(root)


def case_unknown_names_fail_safe_to_the_full_suite(python: str) -> None:
    root = new_runner_fixture()
    try:
        output, exit_code = invoke_runner(root, python, ["test_alpha_passes.py", "test-missing.py"])
        assert_exit_code(1, "the full suite must run when a requested name is unknown, so the failing stub fails", exit_code)
        assert_true(
            "unknown test file(s) requested: test-missing.py" in output,
            f"the runner should name the unknown selection, got: {output}",
        )
        assert_true(
            "1 of 2 test file(s) failed" in output,
            "the fallback must run every discovered file, so the failing stub is caught",
        )
    finally:
        remove_temp_root(root)


def case_empty_names_run_everything(python: str) -> None:
    root = new_runner_fixture()
    try:
        for names in ([], ["all"]):
            output, exit_code = invoke_runner(root, python, names)
            assert_exit_code(1, "the full selection must run the failing stub", exit_code)
            assert_true("1 of 2 test file(s) failed" in output, f"both stub files must run, got: {output}")
            assert_true("surface selection" not in output, "a full selection must not report a narrowed run")
            assert_true("unknown test file" not in output, "all is an explicit full-suite sentinel")
    finally:
        remove_temp_root(root)


# A worker that cannot start a child must record a failure, not vanish.
def case_spawn_failure_counts_as_failed(python: str) -> None:
    root = new_runner_fixture()
    driver = "\n".join(
        [
            "import os, subprocess, sys",
            'tests_dir = os.path.join(os.path.dirname(os.path.abspath(__file__)), "scripts", "tests")',
            "sys.path.insert(0, tests_dir)",
            "import run_all",
            "def raise_spawn(*args, **kwargs):",
            '    raise OSError("spawn failed (fixture)")',
            "subprocess.run = raise_spawn",
            'sys.exit(run_all.main(["--names", "test_alpha_passes.py"]))',
        ]
    )
    write_fixture_file(root, "spawn-failure-driver.py", driver + "\n")
    try:
        completed = subprocess.run(
            [python, str(root / "spawn-failure-driver.py")],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        assert_exit_code(1, "a crashed worker must fail the run", completed.returncode)
        assert_true(
            "spawn failed (fixture)" in output,
            f"the failure must carry the worker's reason, got: {output}",
        )
        assert_true(
            "1 of 1 test file(s) failed" in output,
            f"the crashed suite must count as failed, got: {output}",
        )
        assert_true(
            "all 1 test file(s) passed" not in output,
            f"a crashed worker must never report success, got: {output}",
        )
    finally:
        remove_temp_root(root)


# The gate keeps only the last lines of a failed step (#306). Each planted file fails before a long passing suite in
# name order, so its own replayed output falls out of that tail and only the summary block can carry its reason.
REASON_STUBS: Tuple[Tuple[str, str], ...] = (
    (
        "test_bravo_helper_fails.py",
        'print("  PASS: Before")\nprint("  FAIL: Planted_Case :: planted reason (#306)")\n'
        'print("second line of the planted message")\nraise SystemExit(1)\n',
    ),
    (
        "test_charlie_unittest_fails.py",
        "import unittest\nclass Planted(unittest.TestCase):\n    def test_planted(self):\n"
        '        self.fail("planted unittest reason (#306)")\nunittest.main()\n',
    ),
    ("test_delta_many_fail.py", 'for index in range(20):\n    print(f"  FAIL: Many_{index} :: many")\nraise SystemExit(1)\n'),
    ("test_xray_crashes.py", 'raise RuntimeError("planted crash (#306)")\n'),
)
LONG_OUTPUT_STUB = ("test_yankee_long_output.py", 'for index in range(200):\n    print(f"long output line {index}")\n')


def budget_stubs(count: int) -> Tuple[Tuple[str, str], ...]:
    """Plant ``count`` failing files with five reasons each; together they overflow the tail without a shared budget."""
    return tuple(
        (f"test_budget_{index:02d}.py", f'for case in range(5):\n    print(f"  FAIL: Budget_{index:02d}_{{case}} :: budget")\nraise SystemExit(1)\n')
        for index in range(count)
    )


RULE = "-" * 70
BLOCK = "=" * 70
# Each case: a test file's captured output, then the reason lines the summary keeps for it at the default limit.
# The unittest blocks are Python 3.11 to 3.15 output; parsing them needs no newer interpreter.
REASON_CASES: Tuple[Tuple[str, Tuple[str, ...], Tuple[str, ...]], ...] = (
    ("helper", ("== suite ==", "  PASS: Before", "  FAIL: Case :: message", "detail", "suite: 1 failed"), ("FAIL: Case :: message",)),
    (
        "plain",
        (BLOCK, "FAIL: test_a (m.T.test_a)", RULE, "Traceback (most recent call last):", '  File "t.py", line 4, in test_a',
         "    self.fail()", "AssertionError: plain reason", "", RULE, "Ran 1 test in 0.000s", "", "FAILED (failures=1)"),
        ("FAIL: test_a (m.T.test_a) :: AssertionError: plain reason",),
    ),
    (
        "chained",
        (BLOCK, "ERROR: test_b (m.T.test_b)", RULE, "Traceback (most recent call last):", '  File "t.py", line 7, in test_b',
         "    raise KeyError(1)", "KeyError: 1", "", "During handling of the above exception, another exception occurred:", "",
         "Traceback (most recent call last):", '  File "t.py", line 9, in test_b', "    raise RuntimeError(2)", "RuntimeError: outer reason",
         "", RULE, "Ran 1 test in 0.000s"),
        ("ERROR: test_b (m.T.test_b) :: RuntimeError: outer reason",),
    ),
    (
        "multi-line source",
        (BLOCK, "ERROR: test_c (m.T.test_c)", RULE, "Traceback (most recent call last):", '  File "t.py", line 12, in test_c',
         "    total = (first", "             ~~~~~", "             + second)", "             ^~~~~~~~", "TypeError: source reason", "", RULE),
        ("ERROR: test_c (m.T.test_c) :: TypeError: source reason",),
    ),
    (
        "exception group",
        (BLOCK, "ERROR: test_d (m.T.test_d)", RULE, "  + Exception Group Traceback (most recent call last):",
         '  |   File "t.py", line 4, in test_d', '  |     raise ExceptionGroup("batch", [ValueError("sub")])',
         "  | ExceptionGroup: batch (1 sub-exception)", "  +-+---------------- 1 ----------------", "    | ValueError: sub",
         "    +------------------------------------", "", RULE),
        ("ERROR: test_d (m.T.test_d) :: ExceptionGroup: batch (1 sub-exception)",),
    ),
    (
        "exception group with a raised member",
        (BLOCK, "ERROR: test_e (m.T.test_e)", RULE, "  + Exception Group Traceback (most recent call last):",
         '  |   File "t.py", line 9, in test_e', '  |     raise ExceptionGroup("batch", [raised()])',
         "  | ExceptionGroup: batch (1 sub-exception)", "  +-+---------------- 1 ----------------",
         "    | Traceback (most recent call last):", '    |   File "t.py", line 4, in raised', '    |     raise ValueError("sub")',
         "    | ValueError: member reason", "    +------------------------------------", "", RULE),
        ("ERROR: test_e (m.T.test_e) :: ValueError: member reason",),
    ),
    (
        "no traceback header",
        (BLOCK, "ERROR: test_f (m.U.test_f)", RULE, "RuntimeError: headless reason", "", RULE, "Ran 1 test in 0.000s"),
        ("ERROR: test_f (m.U.test_f) :: RuntimeError: headless reason",),
    ),
    (
        "exception group, then a chained exception",
        (BLOCK, "ERROR: test_h (m.T.test_h)", RULE, "  + Exception Group Traceback (most recent call last):",
         '  |   File "t.py", line 10, in test_h', '  |     raise ExceptionGroup("batch", [ValueError("sub")])',
         "  | ExceptionGroup: batch (1 sub-exception)", "  +-+---------------- 1 ----------------", "    | ValueError: sub",
         "    +------------------------------------", "", "During handling of the above exception, another exception occurred:", "",
         "Traceback (most recent call last):", '  File "t.py", line 13, in test_h', "    total = (first", "             ~~~~~",
         "             + second)", "             ^~~~~~~~", "TypeError: chained reason", "", RULE),
        ("ERROR: test_h (m.T.test_h) :: TypeError: chained reason",),
    ),
    (
        "nested exception group",
        (BLOCK, "ERROR: test_i (m.T.test_i)", RULE, "  + Exception Group Traceback (most recent call last):",
         "  | ExceptionGroup: outer (1 sub-exception)", "  +-+---------------- 1 ----------------",
         "    | Exception Group Traceback (most recent call last):", '    |   File "t.py", line 4, in raised',
         "    | ExceptionGroup: inner (1 sub-exception)", "    +-+---------------- 1 ----------------",
         "      | Traceback (most recent call last):", '      |   File "t.py", line 4, in raised', "      |     raise error",
         "      | ValueError: deep reason", "      +------------------------------------", "", RULE),
        ("ERROR: test_i (m.T.test_i) :: ValueError: deep reason",),
    ),
    (
        "message on the next line",
        (BLOCK, "FAIL: test_j (m.T.test_j)", RULE, "Traceback (most recent call last):", '  File "t.py", line 16, in test_j',
         '    self.fail("\\nnext-line reason")', "AssertionError: ", "next-line reason", "", RULE),
        ("FAIL: test_j (m.T.test_j) :: AssertionError: next-line reason",),
    ),
    (
        "empty message, then a chained exception with no traceback header",
        (BLOCK, "ERROR: test_k (m.U.test_k)", RULE, "ValueError: ", "", "During handling of the above exception, another exception occurred:",
         "", "RuntimeError: after an empty message", "", RULE),
        ("ERROR: test_k (m.U.test_k) :: RuntimeError: after an empty message",),
    ),
    (
        "chain with no traceback header",
        (BLOCK, "ERROR: test_l (m.U.test_l)", RULE, "ValueError: inner", "", "During handling of the above exception, another exception occurred:",
         "", "RuntimeError: headless chain reason", "", RULE),
        ("ERROR: test_l (m.U.test_l) :: RuntimeError: headless chain reason",),
    ),
    (
        "docstring description before the rule",
        (BLOCK, "FAIL: test_m (m.T.test_m)", "A docstring line.", RULE, "Traceback (most recent call last):",
         '  File "t.py", line 7, in test_m', '    self.fail("doc reason")', "AssertionError: doc reason", "", RULE),
        ("FAIL: test_m (m.T.test_m) :: AssertionError: doc reason",),
    ),
    (
        "exception group with no traceback header",
        (BLOCK, "ERROR: test_n (m.U.test_n)", RULE, "  | ExceptionGroup: headless batch (1 sub-exception)",
         "  +-+---------------- 1 ----------------", "    | ValueError: sub", "    +------------------------------------", "", RULE),
        ("ERROR: test_n (m.U.test_n) :: ExceptionGroup: headless batch (1 sub-exception)",),
    ),
    (
        "chain into an exception group with no traceback header",
        (BLOCK, "ERROR: test_o (m.U.test_o)", RULE, "KeyError: 'k'", "", "During handling of the above exception, another exception occurred:",
         "", "  | ExceptionGroup: after (1 sub-exception)", "  +-+---------------- 1 ----------------", "    | ValueError: sub2",
         "    +------------------------------------", "", RULE),
        ("ERROR: test_o (m.U.test_o) :: ExceptionGroup: after (1 sub-exception)",),
    ),
    (
        "child stderr with a traceback in the message",
        (BLOCK, "FAIL: test_p (m.T.test_p)", RULE, "Traceback (most recent call last):", '  File "t.py", line 6, in test_p',
         "    self.assertEqual(r.returncode, 0, r.stderr)", "AssertionError: 1 != 0 : ERROR:root:cache miss, recomputing",
         "Traceback (most recent call last):", '  File "<string>", line 3, in <module>', "ZeroDivisionError: division by zero",
         "fatal: config.json is invalid", "", RULE),
        ("FAIL: test_p (m.T.test_p) :: AssertionError: 1 != 0 : ERROR:root:cache miss, recomputing",),
    ),
    (
        "multi-line diff that quotes a traceback",
        (BLOCK, "FAIL: test_q (m.T.test_q)", RULE, "Traceback (most recent call last):", '  File "t.py", line 6, in test_q',
         "    self.assertEqual(EXPECTED, ACTUAL)", "AssertionError: 'Trac[23 chars] last):\\nValueError: one\\n' != 'Trac[23 chars] last):\\nValueError: two\\n'",
         "  Traceback (most recent call last):", '    File "x.py", line 1, in <module>', "- ValueError: one", "?              --",
         "+ ValueError: two", "?             ++", "", RULE),
        ("FAIL: test_q (m.T.test_q) :: AssertionError: 'Trac[23 chars] last):\\nValueError: one\\n' != 'Trac[23 chars] last):\\nValueError: two\\n'",),
    ),
    (
        "message ending in a colon, then a note",
        (BLOCK, "FAIL: test_r (m.T.test_r)", RULE, "Traceback (most recent call last):", '  File "t.py", line 11, in test_r',
         "    raise error", "AssertionError: expected:", "a note", "", RULE),
        ("FAIL: test_r (m.T.test_r) :: AssertionError: expected:",),
    ),
    (
        "coloured",
        (BLOCK, "\x1b[31mFAIL\x1b[0m\x1b[1;31m: test_g (m.T.test_g)\x1b[0m", RULE, "Traceback (most recent call last):",
         '  File \x1b[35m"t.py"\x1b[0m, line 4', "\x1b[1;35mAssertionError\x1b[0m: \x1b[35mcoloured reason\x1b[0m", "", RULE),
        ("FAIL: test_g (m.T.test_g) :: AssertionError: coloured reason",),
    ),
    ("crash", ("Traceback (most recent call last):", '  File "t.py", line 1', "    boom()", "NameError: crash reason"),
     ("Traceback (most recent call last):", '  File "t.py", line 1', "    boom()", "NameError: crash reason")),
    ("timing only", ("[run-all] test_x.py: 0.010s",), ()),
)


def case_failure_reasons_read_each_output_format() -> None:
    for label, output, expected in REASON_CASES:
        actual = run_all.failure_reasons("test_x.py", "\n".join(output), run_all.REASON_LINES_PER_FILE)
        assert_true(tuple(actual) == expected, f"{label}: expected {list(expected)}, got {actual}")
        # With 21 or more failed files each file gets one line: a case keeps its message, a crash its last line.
        single = run_all.failure_reasons("test_x.py", "\n".join(output), 1)
        assert_true(tuple(single) == (expected[-1:] if label == "crash" else expected[:1]), f"{label} at one line: got {single}")


def gate_tail_of_planted_run(python: str, stubs: Sequence[Tuple[str, str]], environment: Dict[str, str]) -> Tuple[List[str], str]:
    """Run the sandboxed runner over the stubs and return the gate's tail of the run, and its stdout."""
    root = new_runner_fixture()
    for name, source in (*stubs, LONG_OUTPUT_STUB):
        write_fixture_file(root, f"scripts/tests/{name}", source)
    try:
        completed = subprocess.run(
            [python, str(root / "scripts" / "tests" / "run_all.py")],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
            env=environment,
        )
        assert_exit_code(1, "the planted failures must fail the run", completed.returncode)
        stdout = completed.stdout or ""
        tail = gate._tail(f"exited {completed.returncode}", stdout, completed.stderr or "", gate.FAILURE_OUTPUT_LINES)
        return tail.splitlines(), stdout
    finally:
        remove_temp_root(root)


def case_failure_reasons_survive_the_gate_tail(python: str) -> None:
    plain = dict(os.environ, PYTHON_COLORS="0")
    # Python 3.13 and newer colour the planted tracebacks under FORCE_COLOR; the summary must read the same.
    coloured = {key: value for key, value in os.environ.items() if key not in ("PYTHON_COLORS", "NO_COLOR")}
    coloured["FORCE_COLOR"] = "1"
    for environment in (plain, coloured):
        tail, stdout = gate_tail_of_planted_run(python, REASON_STUBS, environment)
        replay = stdout.splitlines()
        planted = "  FAIL: Planted_Case :: planted reason (#306)"
        assert_true(planted in replay, f"the replay must carry the planted line, got: {stdout}")
        assert_true(
            gate.FAILURE_OUTPUT_LINES < len(replay) - replay.index(planted),
            "the long suite must push the replayed line out of the gate's tail, or this case proves nothing",
        )
        rendered = "\n".join(tail)
        for expected in (
            "test_bravo_helper_fails.py: FAIL: Planted_Case :: planted reason (#306)",
            "test_charlie_unittest_fails.py: FAIL: test_planted (__main__.Planted",
            "test_xray_crashes.py: RuntimeError: planted crash (#306)",
            "test_zulu_fails.py: exited 1 with no output",
            "Self-tests: 5 of 7 test file(s) failed.",
        ):
            assert_true(any(line.startswith(expected) for line in tail), f"the gate's tail must keep {expected!r}, got:\n{rendered}")
        case = "test_charlie_unittest_fails.py: FAIL: test_planted (__main__.Planted"
        message = ":: AssertionError: planted unittest reason (#306)"
        assert_true(any(line.startswith(case) and line.endswith(message) for line in tail), f"a unittest case keeps its message:\n{rendered}")
        many = [line for line in tail if line.startswith("test_delta_many_fail.py: ")]
        limit = run_all.REASON_LINES_PER_FILE
        assert_true(len(many) == limit, f"one file must keep {limit} lines for its 20 reasons, got {len(many)}:\n{rendered}")
        assert_true(many[-1].endswith(f"{20 - (limit - 1)} more line(s) in its output above"), f"a capped file must say so:\n{rendered}")
        assert_true(
            tail[-1]
            == "Failing file(s): test_bravo_helper_fails.py, test_charlie_unittest_fails.py, test_delta_many_fail.py, "
            "test_xray_crashes.py, test_zulu_fails.py",
            f"the failing file names must stay the last line, got:\n{rendered}",
        )


def case_failure_reasons_share_the_gate_tail(python: str) -> None:
    # 30 files fit the budget at one line each. 60 files pass it, and at one line each would overflow the 60-line tail;
    # the files past the budget are only counted.
    for count in (30, 60):
        stubs = budget_stubs(count)
        tail, _ = gate_tail_of_planted_run(python, stubs, dict(os.environ, PYTHON_COLORS="0"))
        rendered = "\n".join(tail)
        failed = [name for name, _ in stubs] + ["test_zulu_fails.py"]
        explained = failed[: run_all.SUMMARY_REASON_LINES]
        assert_true("Failure reasons:" in tail, f"{count} files: the whole summary must fit in the gate's tail, got:\n{rendered}")
        for name in explained:
            assert_true(any(line.startswith(f"{name}: ") for line in tail), f"{count} files: the tail must keep a reason for {name}, got:\n{rendered}")
        hidden = len(failed) - len(explained)
        counted = f"{hidden} more failed file(s) past the line budget; see their output above"
        assert_true((counted in tail) == (0 < hidden), f"{count} files: only files past the budget are counted, got:\n{rendered}")
        assert_true(f"Self-tests: {len(failed)} of {count + 3} test file(s) failed." in tail, f"{count} files: the counts must stay, got:\n{rendered}")
        assert_true(tail[-1].startswith("Failing file(s): test_budget_00.py, "), f"{count} files: the file names must stay last, got:\n{rendered}")


def case_bounds_parallel_files(python: str) -> None:
    root = new_runner_fixture()
    driver = """import subprocess, sys, threading, time
from pathlib import Path
sys.path.insert(0, str(Path(__file__).parent / "scripts" / "tests"))
import run_all
lock = threading.Lock()
active = peak = completed = 0
def probe(arguments, **kwargs):
    global active, peak, completed
    with lock:
        active += 1
        peak = max(peak, active)
    time.sleep(0.05)
    with lock:
        active -= 1
        completed += 1
    return subprocess.CompletedProcess(arguments, 0, stdout="passed", stderr="")
run_all.subprocess.run = probe
assert run_all.run_tests([f"test_{index}.py" for index in range(12)], sys.executable) == 0
assert completed == 12, completed
assert peak <= run_all.max_file_workers(), peak
"""
    write_fixture_file(root, "workers.py", driver)
    try:
        completed = subprocess.run([python, str(root / "workers.py")], capture_output=True, text=True, check=False)
        assert_exit_code(0, f"file workers must stay bounded and complete every file: {completed.stderr}", completed.returncode)
    finally:
        remove_temp_root(root)


def case_overlaps_files_after_bridge_startup(python: str) -> None:
    root = new_runner_fixture()
    driver = """import contextlib, io, subprocess, sys, threading
from pathlib import Path
sys.path.insert(0, str(Path(__file__).parent / "scripts" / "tests"))
import run_all
mode = sys.argv[1]
run_all.sys.platform = mode if mode in ("win32", "darwin") else "linux"
bypass = mode in ("win32", "darwin")
startup_file = "test_unity_mcp_host.py"
archive_file = "test_validate_unitypackage.py"
announced = threading.Event()
finished = threading.Event()
other_started = threading.Event()
lock = threading.Lock()
completed = []
submitted = []
markers = []
instances = 0
original_submit = run_all.concurrent.futures.ThreadPoolExecutor.submit
def submit(pool, function, name, *args):
    submitted.append(name)
    return original_submit(pool, function, name, *args)
run_all.concurrent.futures.ThreadPoolExecutor.submit = submit
class Bridge:
    def __init__(self, arguments, **kwargs):
        global instances
        assert Path(arguments[1]).name == startup_file
        with lock:
            instances += 1
            first = instances == 1
        if first:
            assert not other_started.is_set(), "Other files must wait for startup."
        marker = kwargs["env"]["DXAUDIO_HARNESS_STARTUP_MARKER"]
        markers.append(marker)
        if mode == "spawn-failure":
            with lock:
                completed.append(startup_file)
            finished.set()
            raise OSError("bridge launch failed")
        self.stdout = self.lines(marker)
    def lines(self, marker):
        yield "ordinary startup output\\n"
        if mode.startswith("ready"):
            announced.set()
            yield marker + "\\n"
        yield "ordinary final output\\n"
    def __enter__(self):
        return self
    def __exit__(self, *arguments):
        return None
    def wait(self):
        if mode.startswith("ready"):
            assert other_started.wait(5), "Ready bridge must overlap another file."
        with lock:
            completed.append(startup_file)
        finished.set()
        return 0 if mode.startswith("ready") or mode == "skipped-startup" else 9
def probe(arguments, **kwargs):
    name = Path(arguments[1]).name
    if bypass:
        assert "env" not in kwargs, "Other platforms must retain normal capture."
    else:
        assert name != startup_file, "Bridge startup must be captured."
        assert announced.is_set() if mode.startswith("ready") else finished.is_set()
    other_started.set()
    with lock:
        completed.append(name)
    return subprocess.CompletedProcess(arguments, 0, stdout="passed", stderr="")
run_all.subprocess.Popen = Bridge
run_all.subprocess.run = probe
selected = [f"test_{index}.py" for index in range(6)] + [startup_file, archive_file]
if mode == "ready-repeated":
    selected.append(startup_file)
output = io.StringIO()
with contextlib.redirect_stdout(output):
    result = run_all.run_tests(selected, sys.executable)
assert result == (0 if bypass or mode.startswith("ready") or mode == "skipped-startup" else 1), (result, output.getvalue())
assert sorted(completed) == sorted(selected), completed
remaining = list(selected)
remaining.remove(startup_file)
remaining.sort(key=lambda name: name != archive_file)
assert submitted == (selected if bypass else [startup_file, *remaining]), submitted
rendered = output.getvalue()
if mode == "spawn-failure":
    assert "bridge launch failed" in rendered, rendered
elif not bypass:
    assert "ordinary startup output" in rendered and "ordinary final output" in rendered
assert all(marker not in rendered for marker in markers), rendered
"""
    write_fixture_file(root, "startup.py", driver)
    try:
        for mode in ("ready", "failed-before-ready", "spawn-failure", "skipped-startup", "ready-repeated", "win32", "darwin"):
            result = subprocess.run([python, str(root / "startup.py"), mode], capture_output=True, text=True, check=False, timeout=30)
            assert_exit_code(0, f"{mode} must preserve startup, overlap and failure contracts: {result.stdout} {result.stderr}", result.returncode)
    finally:
        remove_temp_root(root)


def main() -> int:
    print("== run-all self-tests ==")

    # The runner is typed Python (issue #171); the tests only need a working
    # interpreter because the stub suites never touch a toolchain.
    python = find_python()

    run_case("Names_RunsOnlyTheSelectedFiles", lambda: case_names_run_only_the_selected_files(python))
    run_case("UnknownNames_FailSafeToTheFullSuite", lambda: case_unknown_names_fail_safe_to_the_full_suite(python))
    run_case("EmptyNames_RunEverything", lambda: case_empty_names_run_everything(python))
    run_case("Concurrency_BoundsFileWorkers", lambda: case_bounds_parallel_files(python))
    run_case("Concurrency_CoordinatesStartup", lambda: case_overlaps_files_after_bridge_startup(python))
    run_case("SpawnFailure_CountsAsFailed", lambda: case_spawn_failure_counts_as_failed(python))
    run_case("FailureReasons_ReadEachOutputFormat", case_failure_reasons_read_each_output_format)
    run_case("FailureReasons_SurviveTheGateTail", lambda: case_failure_reasons_survive_the_gate_tail(python))
    run_case("FailureReasons_ShareTheGateTail", lambda: case_failure_reasons_share_the_gate_tail(python))

    failures = failure_count()
    if failures > 0:
        print(f"run-all self-tests: {failures} failed")
        return 1
    print("run-all self-tests: all passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
