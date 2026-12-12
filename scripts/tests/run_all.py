#!/usr/bin/env python3
"""Runs the harness self-test suite, optionally narrowed by surface (issue #171).

Every ``test_*.py`` file next to this script runs in a child interpreter
with its output captured and replayed in name order. At most
``max_file_workers()`` files run at once - four on small CI runners, up to
eight on larger hosts - bounding the nested Node/Bash/Python subprocess
load. The suite is typed
Python after the issue #171 migration, so the selection runs on any
interpreter, including hosts that never had PowerShell.

``--names`` takes the same comma-separated test file names the fast check's
surface selection produces; an unknown name fails safe to the full suite,
so a stale mapping or a typo can never silently run a zero-test suite.
When no test file is found the runner reports it and exits 0, like the
original.

The runner stays deliberately self-contained (one file, standard library
only) so the self-tests can copy it into a sandbox tree and exercise it
against stub suites; its discovery therefore keeps its own glob instead of
importing the scope module.

Workers fail closed: a child that cannot start, or a worker thread that
crashes, records a failed result, and the verdict verifies that every
selected file produced a result, so a resource error under suite
concurrency can never report success.

Launch with ``python scripts/tests/run_all.py`` (or ``uv run
scripts/tests/run_all.py``); any Python 3.9+ interpreter works.
"""

from __future__ import annotations

import argparse
import concurrent.futures
import os
import re
import subprocess
import sys
import threading
import time
from pathlib import Path
from typing import Callable, List, Optional, Sequence, Tuple

TESTS_DIR = Path(__file__).resolve().parent
# The summary's reason lines share this budget, well inside the gate's 60-line
# tail (#306). Each failed file gets an equal share of at most
# REASON_LINES_PER_FILE lines and at least one line; failed files past the
# budget are counted on one line instead.
SUMMARY_REASON_LINES = 40
REASON_LINES_PER_FILE = 8
# unittest's TextTestResult.separator2: the rule under a FAIL: or ERROR: header.
UNITTEST_RULE = "-" * 70
# Python 3.13 and newer colour tracebacks and unittest headers under FORCE_COLOR.
ANSI_SGR = re.compile(r"\x1b\[[0-9;]*m")
# An exception group's traceback starts with this header, and each of its
# lines keeps one "|" or "+" margin after its nesting indent.
GROUP_HEADER = re.compile(r"^ *\+ Exception Group Traceback")
GROUP_DECORATION = re.compile(r"^ *[|+] ?")
# The headers of a traceback and of an exception group's traceback.
TRACEBACK_HEADERS = ("Traceback (most recent call last):", "Exception Group Traceback (most recent call last):")
# A first exception line whose message starts on the next line.
BARE_EXCEPTION = re.compile(r"[\w.]+:")
# The lines that join one exception of a chain to the next.
CHAIN_SEPARATORS = (
    "During handling of the above exception, another exception occurred:",
    "The above exception was the direct cause of the following exception:",
)


def max_file_workers() -> int:
    """Return the file-worker bound for this host.

    Each file spawns its own nested Node/Bash/Python children, so the floor
    of four keeps small CI runners free of nested-startup starvation and
    leaves runner scheduling unchanged. Larger hosts may overlap more of the
    cold per-interpreter I/O that dominates a full-suite run, up to a cap of
    eight so nested children always keep headroom (measured on a 12-core
    host: warm full-suite wall 34.5s at four workers, 16.6-21.6s at eight).
    """
    return max(4, min(os.cpu_count() or 4, 8))


def discover_test_files() -> List[str]:
    """List the test file names in name order.

    Helper modules never match the ``test_*.py`` pattern by design, so the
    suite can never try to execute one.
    """
    return sorted(path.name for path in TESTS_DIR.glob("test_*.py"))


def resolve_selection(names_csv: str, available: Sequence[str]) -> Tuple[List[str], bool]:
    """Resolve ``--names`` to selected files, failing safe to the full suite."""
    requested = [name.strip() for name in names_csv.split(",") if name.strip()]
    if not requested or requested == ["all"]:
        return list(available), False
    unknown = [name for name in requested if name not in available]
    if unknown:
        print(f"[run-all] unknown test file(s) requested: {', '.join(unknown)}; running the full suite.")
        return list(available), False
    return requested, True


def run_tests(selected: Sequence[str], python_executable: str) -> int:
    """Run each test in a child interpreter and replay the captured output in name order.

    Every selected file must produce exactly one recorded result before the
    verdict is computed: a worker that crashes records a failed result, and
    a file whose result never arrives is counted as failed, so a resource
    error under suite concurrency can never report success.
    """
    results: List[Tuple[str, Optional[int], str]] = []
    lock = threading.Lock()
    startup_ready = threading.Event()
    startup_file = "test_unity_mcp_host.py"
    coordinate_startup = sys.platform.startswith("linux") and startup_file in selected
    startup_marker = f"[run-all-ready:{os.getpid()}:{time.perf_counter_ns()}]"

    def run_one(name: str) -> Tuple[str, Optional[int], str]:
        if coordinate_startup and name == startup_file:
            try:
                environment = dict(os.environ, DXAUDIO_HARNESS_STARTUP_MARKER=startup_marker)
                with subprocess.Popen(
                    [python_executable, str(TESTS_DIR / name)],
                    stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                    text=True, encoding="utf-8", errors="replace", env=environment,
                ) as child:
                    if child.stdout is None:
                        raise RuntimeError("Bridge startup output is unavailable.")
                    lines: List[str] = []
                    for line in child.stdout:
                        if line.rstrip("\r\n") == startup_marker:
                            startup_ready.set()
                        else:
                            lines.append(line)
                    return name, child.wait(), "".join(lines).rstrip()
            finally:
                # A failed or skipped startup must still release the other files.
                startup_ready.set()
        completed = subprocess.run(
            [python_executable, str(TESTS_DIR / name)],
            capture_output=True,
            text=True,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        output = ((completed.stdout or "") + (completed.stderr or "")).rstrip()
        return name, completed.returncode, output

    # Linux measurements favor quiet bridge startup followed by overlapping I/O.
    # Other platforms retain their existing launch path and input ordering.
    queued = list(selected)
    # Each file can spawn its own subprocesses. Bound file concurrency so
    # cold Node/Bash startups are not starved on the Windows CI runner;
    # ``max_file_workers`` keeps the runner-sized floor at four.
    with concurrent.futures.ThreadPoolExecutor(max_workers=max_file_workers()) as executor:
        futures: List[concurrent.futures.Future[None]] = []
        if coordinate_startup:
            queued.remove(startup_file)
            futures.append(executor.submit(_collect, startup_file, run_one, results, lock))
            startup_ready.wait()
            queued.sort(key=lambda name: name != "test_validate_unitypackage.py")
        futures.extend(executor.submit(_collect, name, run_one, results, lock) for name in queued)
        for future in futures:
            future.result()

    # Completeness belt: a selected file without a recorded result cannot
    # count as passed. The worker conversion below should make this
    # unreachable; it pins the verdict against any future gap.
    recorded = {name for name, _, _ in results}
    for name in selected:
        if name not in recorded:
            results.append((name, None, "[run-all] ERROR: no result recorded; the worker crashed before reporting"))

    failed: List[Tuple[str, Optional[int], str]] = []
    for name, exit_code, output in sorted(results):
        print(f"\nRunning {name}...")
        print(output)
        if exit_code != 0:
            failed.append((name, exit_code, output))

    print()
    if not failed:
        print(f"Self-tests: all {len(selected)} test file(s) passed.")
        return 0
    # The gate keeps only the last lines of a failed step, so a failed file's
    # replayed output above can be cut off (#306). The summary block repeats
    # each failed file's reasons, then the counts, and names the failed files
    # on the last line, which always survives.
    limit = max(1, min(REASON_LINES_PER_FILE, SUMMARY_REASON_LINES // len(failed)))
    print("Failure reasons:")
    for name, exit_code, output in failed[:SUMMARY_REASON_LINES]:
        for reason in failure_reasons(name, output, limit) or [f"exited {exit_code} with no output"]:
            print(f"{name}: {reason}")
    if SUMMARY_REASON_LINES < len(failed):
        print(f"{len(failed) - SUMMARY_REASON_LINES} more failed file(s) past the line budget; see their output above")
    print(f"Self-tests: {len(failed)} of {len(selected)} test file(s) failed.")
    print(f"Failing file(s): {', '.join(name for name, _, _ in failed)}")
    return 1


def failure_reasons(name: str, output: str, limit: int) -> List[str]:
    """Return at most ``limit`` lines that say why ``name`` failed.

    A ``_test_helpers`` case prints ``  FAIL: <case> :: <message>``. A
    ``unittest`` case prints a ``FAIL:`` or ``ERROR:`` header above a dashed
    rule, and its message is the line that ends the block's last traceback;
    it gives one line in the same shape. The first cases are kept. A file with neither, such as one that
    crashed before its first case, gives its last lines, where a traceback
    ends. Colour codes are removed first.
    """
    lines = ANSI_SGR.sub("", output).splitlines()
    reasons: List[str] = []
    for index, line in enumerate(lines):
        if line.startswith("  FAIL: "):
            reasons.append(line.strip())
        elif line.startswith(("FAIL: ", "ERROR: ")) and UNITTEST_RULE in lines[index + 1 : index + 3]:
            # A test method's docstring puts its first line between the header and the rule.
            rule = lines.index(UNITTEST_RULE, index + 1)
            exception = _unittest_exception(lines[rule + 1 :])
            reasons.append(line if exception is None else f"{line} :: {exception}")
    if not reasons:
        timing = f"[run-all] {name}: "
        return [line for line in lines if line.strip() and not line.startswith(timing)][-limit:]
    if len(reasons) <= limit:
        return reasons
    if limit == 1:
        return reasons[:1]
    kept = limit - 1
    return [*reasons[:kept], f"{len(reasons) - kept} more line(s) in its output above"]


def _unittest_exception(block: Sequence[str]) -> Optional[str]:
    """Return the first line of the last exception before the next ``unittest`` rule.

    A block is a chain of exceptions. One starts at the first unindented line
    at the block's start (``sys.tracebacklimit = 0`` prints no traceback),
    after a chain separator, or after a traceback's indented frames. A
    traceback header counts only before the first exception, after a chain
    separator, or inside a group, so a traceback quoted in a message, such
    as a child's stderr, cannot replace the reason. An exception group starts
    at its traceback header, or, with no header, at a margin line where an
    exception can start outside frames; its margin is removed while its
    lines keep one. A bare ``Name:`` first line takes the next line, where
    its message starts.
    """
    exception: Optional[str] = None
    expecting = True
    frames = False
    separated = False
    folding = False
    group = False
    for line in block:
        if line.startswith((UNITTEST_RULE, "=" * 70)):
            break
        margin = line.lstrip().startswith(("|", "+"))
        group = margin and (group or GROUP_HEADER.match(line) is not None or (expecting and not frames))
        content = GROUP_DECORATION.sub("", line) if group else line
        text = content.strip()
        if not text:
            continue
        if text in CHAIN_SEPARATORS:
            expecting = separated = True
            frames = folding = False
        elif text in TRACEBACK_HEADERS and (exception is None or separated or group):
            expecting = frames = True
            separated = folding = False
        elif folding and exception is not None:
            exception = f"{exception} {text}"
            folding = False
        elif expecting and not content[0].isspace():
            exception = content.rstrip()
            expecting = frames = separated = False
            folding = BARE_EXCEPTION.fullmatch(exception) is not None
    return exception


def _collect(
    name: str,
    run_one: Callable[[str], Tuple[str, Optional[int], str]],
    results: List[Tuple[str, Optional[int], str]],
    lock: threading.Lock,
) -> None:
    started = time.perf_counter()
    try:
        result: Tuple[str, Optional[int], str] = run_one(name)
    except Exception as error:
        # A crashed worker (spawn failure, resource limits) must record a
        # failed result; a dead thread that records nothing would otherwise
        # let the suite report success. ``None`` counts as failed because
        # it is not the exit code of a test that ran.
        result = (name, None, f"[run-all] ERROR: could not run {name}: {error!r}")
    elapsed = time.perf_counter() - started
    result_name, exit_code, output = result
    result = (result_name, exit_code, f"{output}\n[run-all] {name}: {elapsed:.3f}s")
    with lock:
        results.append(result)


def main(argv: Optional[Sequence[str]] = None) -> int:
    parser = argparse.ArgumentParser(
        prog="run-all",
        description="Run the harness self-test suite, optionally narrowed to named test files.",
    )
    parser.add_argument(
        "--names",
        default="",
        help="comma-separated test file names; empty or all runs everything",
    )
    options = parser.parse_args(argv)

    available = discover_test_files()
    if not available:
        print("No self-tests found.")
        return 0

    selected, narrowed = resolve_selection(options.names, available)
    if narrowed:
        print(f"[run-all] surface selection: {len(selected)} test file(s): {', '.join(selected)}")

    return run_tests(selected, sys.executable)


if __name__ == "__main__":
    sys.exit(main())
