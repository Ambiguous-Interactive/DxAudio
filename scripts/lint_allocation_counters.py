#!/usr/bin/env python3
"""Only ``AllocationCounter.cs`` reads an allocation counter in the tests (#275).

``Tests/Editor/Core/AllocationCounter.cs`` owns every allocation count under
``Tests/`` and ``.net-tests/``. In Unity it counts ``GC.Alloc`` profiler
samples on the calling thread, because the thread's byte count reads 0 under
Mono. On .NET it counts allocated bytes and also fails a window in which the
JIT compiled code on the test thread, because a compile can grow a runtime
table there (#277). A test that reads a counter itself can pass on a false 0
or fail on a table that a compile grew.

This lint fails a C# file under those roots, other than
``Tests/Editor/Core/AllocationCounter.cs``, that names
``GetAllocatedBytesForCurrentThread``, ``GetTotalAllocatedBytes`` or the
``"GC.Alloc"`` marker. Comments are not masked: the counters are explained in
``AllocationCounter.cs``, and other files refer to it instead. ``Runtime/``
is out of scope, because the Mix Monitor's performance capture records
``GC.Alloc`` for users. Build output under ``bin/`` and ``obj/`` is skipped.

'--paths' scans only the named C# files that sit under the scan roots;
'--verbose' prints the scanned file count when clean.
``ALLOCATION_COUNTER_ROOTS`` and ``ALLOCATION_COUNTER_OWNER`` override the scan
roots and the owner file for the self-test. Only the owner file itself is
exempt: a copy with the same name elsewhere is checked. Exit codes: 0 = clean,
1 = a direct read remains, 2 = usage error.
"""

from __future__ import annotations

import os
import re
import sys
from pathlib import Path

sys.dont_write_bytecode = True

from repo_walk import SkipMatcher, build_skip_matcher, iter_files  # noqa: E402 - set bytecode policy before local import.

REPO_ROOT = Path(__file__).resolve().parent.parent

SCAN_ROOTS = (
    [root for root in os.environ["ALLOCATION_COUNTER_ROOTS"].split(os.pathsep) if root]
    if os.environ.get("ALLOCATION_COUNTER_ROOTS")
    else ["Tests", ".net-tests"]
)

OWNER = "Tests/Editor/Core/AllocationCounter.cs"
OWNER_PATH = Path(os.environ.get("ALLOCATION_COUNTER_OWNER") or REPO_ROOT / OWNER).resolve()
COUNTER = re.compile(
    r'\bGetAllocatedBytesForCurrentThread\b|\bGetTotalAllocatedBytes\b|"GC\.Alloc"'
)


def _root_matchers() -> list[tuple[Path, SkipMatcher]]:
    matchers: list[tuple[Path, SkipMatcher]] = []
    for root in SCAN_ROOTS:
        absolute_root = Path(root) if Path(root).is_absolute() else REPO_ROOT / root
        matchers.append(
            (
                absolute_root.resolve(),
                build_skip_matcher(REPO_ROOT, start=absolute_root, skip_ignored_files=True),
            )
        )
    return matchers


def in_scope(path: Path, matchers: list[tuple[Path, SkipMatcher]] | None = None) -> bool:
    """Return whether a C# file sits under a scan root, outside skipped paths."""
    if path.suffix.lower() != ".cs":
        return False
    resolved = path.resolve()
    root_matchers = _root_matchers() if matchers is None else matchers
    for resolved_root, matcher in root_matchers:
        try:
            resolved.relative_to(resolved_root)
        except ValueError:
            continue
        return not matcher.is_skipped(path)
    return False


def is_owner(path: Path) -> bool:
    return path.resolve() == OWNER_PATH


def display(path: Path) -> str:
    resolved = path.resolve()
    try:
        return resolved.relative_to(REPO_ROOT).as_posix()
    except ValueError:
        return resolved.as_posix()


def check(path: Path) -> list[str]:
    """Report each line of a file that names an allocation counter."""
    lines = path.read_text(encoding="utf-8-sig").splitlines()
    return [
        f"{display(path)}:{number}: names {match.group(0)}."
        for number, line in enumerate(lines, 1)
        for match in COUNTER.finditer(line)
    ]


def scan(paths: list[str]) -> list[Path]:
    """Return the files to check; --paths keeps the per-edit loop to the diff."""
    if paths:
        matchers = _root_matchers()
        named = (Path(path) if Path(path).is_absolute() else REPO_ROOT / path for path in paths)
        return [path for path in named if path.is_file() and in_scope(path, matchers)]
    files: list[Path] = []
    for root in SCAN_ROOTS:
        absolute_root = Path(root) if Path(root).is_absolute() else REPO_ROOT / root
        files.extend(
            iter_files(
                REPO_ROOT,
                start=absolute_root,
                suffixes=(".cs",),
                skip_ignored_files=True,
            )
        )
    return files


def main() -> int:
    arguments = sys.argv[1:]
    verbose = "--verbose" in arguments
    paths: list[str] = []
    if "--paths" in arguments:
        start = arguments.index("--paths") + 1
        paths = [value for value in arguments[start:] if not value.startswith("--")]
    elif arguments and arguments != ["--verbose"]:
        print("usage: lint_allocation_counters.py [--paths FILE...] [--verbose]", file=sys.stderr)
        return 2

    files = scan(paths)
    failures: list[str] = []
    for path in files:
        if not is_owner(path):
            failures.extend(check(path))

    if failures:
        print(
            f"Only {OWNER} may read an allocation counter (#275). Count with AllocationCounter.Count "
            "or AllocationCounter.AssertNoAllocations, and name AllocationCounter in prose.",
            file=sys.stderr,
        )
        for failure in failures:
            print(f"  {failure}", file=sys.stderr)
        return 1

    if verbose:
        print(f"Allocation counters read only by {OWNER}: {len(files)} file(s) scanned.")
    return 0


if __name__ == "__main__":
    try:
        sys.exit(main())
    except Exception as error:  # pragma: no cover - fail closed on any surprise
        print(f"error: {error}", file=sys.stderr)
        sys.exit(1)
