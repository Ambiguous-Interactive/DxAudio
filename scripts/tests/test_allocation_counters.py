#!/usr/bin/env python3
"""Allocation-counter self-tests: only ``AllocationCounter.cs`` reads a counter in the tests (#275)."""

from __future__ import annotations

import os
import re
import sys
from pathlib import Path
from typing import TYPE_CHECKING

if TYPE_CHECKING:
    from collections.abc import Sequence

sys.dont_write_bytecode = True

from _test_helpers import (  # noqa: E402 - helpers are imported after the bytecode policy is set.
    assert_exit_code,
    assert_true,
    failure_count,
    find_python,
    new_temp_root,
    remove_temp_root,
    run_cases,
    run_tool_output,
    write_fixture_file,
)

TESTS_DIR = Path(__file__).resolve().parent
SCRIPTS_DIR = TESTS_DIR.parent
LINT_SCRIPT = SCRIPTS_DIR / "lint_allocation_counters.py"

OWNER = """namespace Fixture
{
    public static class AllocationCounter
    {
        public static long Count()
        {
            return System.GC.GetAllocatedBytesForCurrentThread() + System.GC.GetTotalAllocatedBytes(false);
        }

        public const string Marker = "GC.Alloc";
    }
}
"""

PROBE = """namespace Fixture
{
    public sealed class ProbeTests
    {
        public void AWarmedBlockAllocatesNothing()
        {
            System.Action block = () => { };
            AllocationCounter.AssertNoAllocations(block, 100, "A block");
        }
    }
}
"""


def run_fixture(
    files: Sequence[tuple[str, str]],
    arguments: Sequence[str] = (),
    expect: int = 0,
    messages: Sequence[str] = (),
) -> str:
    root = new_temp_root(prefix="allocation-counters-")
    try:
        write_fixture_file(root, "Tests/Editor/Core/AllocationCounter.cs", OWNER)
        for relative, source in files:
            write_fixture_file(root, relative, source)
        env = dict(os.environ)
        env["ALLOCATION_COUNTER_ROOTS"] = os.pathsep.join(
            (str(root / "Tests"), str(root / ".net-tests"))
        )
        env["ALLOCATION_COUNTER_OWNER"] = str(root / "Tests/Editor/Core/AllocationCounter.cs")
        resolved: list[str] = [
            str(root / value) if value.endswith(".cs") else value for value in arguments
        ]
        output, code = run_tool_output([find_python(), str(LINT_SCRIPT), *resolved], env=env)
        assert_exit_code(expect, f"fixture outcome: {output}", code)
        for message in messages:
            assert_true(message in output, f"expected {message!r} in: {output}")
        return output
    finally:
        remove_temp_root(root)


def planted(statement: str) -> str:
    return PROBE.replace('AllocationCounter.AssertNoAllocations(block, 100, "A block");', statement)


def case_passes_when_only_the_owner_reads_a_counter() -> None:
    run_fixture(
        [(".net-tests/ProbeTests.cs", PROBE), ("Tests/Editor/Unity/ProbeTests.cs", PROBE)],
        ["--verbose"],
        0,
        ["3 file(s) scanned."],
    )


def case_fails_on_a_thread_byte_read_in_a_dotnet_probe() -> None:
    source = planted("long before = System.GC.GetAllocatedBytesForCurrentThread();")
    run_fixture(
        [(".net-tests/ProbeTests.cs", source)],
        [],
        1,
        [
            ".net-tests/ProbeTests.cs:8: names GetAllocatedBytesForCurrentThread.",
            "Only Tests/Editor/Core/AllocationCounter.cs",
        ],
    )


def case_fails_on_a_total_byte_read_in_a_unity_test() -> None:
    source = planted("long before = System.GC.GetTotalAllocatedBytes(precise: true);")
    run_fixture(
        [("Tests/Editor/Unity/ProbeTests.cs", source)],
        [],
        1,
        ["Tests/Editor/Unity/ProbeTests.cs:8: names GetTotalAllocatedBytes."],
    )


def case_fails_on_the_profiler_marker_outside_the_owner() -> None:
    source = planted(
        'using Unity.Profiling.ProfilerRecorder recorder = new(Unity.Profiling.ProfilerCategory.Internal, "GC.Alloc");'
    )
    run_fixture(
        [("Tests/Editor/Unity/ProbeTests.cs", source)],
        [],
        1,
        ['ProbeTests.cs:8: names "GC.Alloc".'],
    )


def case_fails_on_a_counter_named_in_prose() -> None:
    source = PROBE.replace(
        "    public sealed class",
        "    /// <summary>Reads <c>GC.GetAllocatedBytesForCurrentThread</c>.</summary>\n    public sealed class",
    )
    run_fixture(
        [("Tests/Editor/Core/ProbeTests.cs", source)],
        [],
        1,
        ["ProbeTests.cs:3: names GetAllocatedBytesForCurrentThread."],
    )


def case_fails_on_a_copy_that_shares_the_owner_name() -> None:
    copy = "Tests/Editor/Core/AllocationCounter.cs"
    run_fixture(
        [(f".net-tests/Fixtures/{copy}", OWNER), (f"Tests/Editor/Unity/{copy}", OWNER)],
        [],
        1,
        [
            f".net-tests/Fixtures/{copy}:7: names GetAllocatedBytesForCurrentThread.",
            f'Tests/Editor/Unity/{copy}:10: names "GC.Alloc".',
        ],
    )


def case_ignores_the_marker_named_as_a_unit() -> None:
    source = PROBE.replace(
        "    public sealed class",
        "    // Counts GC.Alloc samples through AllocationCounter.\n    public sealed class",
    )
    run_fixture(
        [("Tests/Editor/Core/ProbeTests.cs", source)], ["--verbose"], 0, ["2 file(s) scanned."]
    )


def case_skips_build_output() -> None:
    source = planted("long before = System.GC.GetAllocatedBytesForCurrentThread();")
    run_fixture(
        [
            (".net-tests/obj/Release/Generated.cs", source),
            (".net-tests/bin/Debug/Generated.cs", source),
        ],
        ["--verbose"],
        0,
        ["1 file(s) scanned."],
    )


def case_paths_check_only_named_files_under_the_roots() -> None:
    source = planted("long before = System.GC.GetAllocatedBytesForCurrentThread();")
    files = [
        ("Runtime/Players/Capture.cs", source),
        (".net-tests/ProbeTests.cs", source),
        ("Tests/Editor/Unity/Clean.cs", PROBE),
    ]
    run_fixture(
        files,
        ["--paths", "Runtime/Players/Capture.cs", "Tests/Editor/Unity/Clean.cs", "--verbose"],
        0,
        ["1 file(s) scanned."],
    )
    output = run_fixture(
        files,
        ["--paths", "Runtime/Players/Capture.cs", ".net-tests/ProbeTests.cs"],
        1,
        ["ProbeTests.cs:8"],
    )
    assert_true("Capture.cs" not in output, f"Runtime is out of scope: {output}")


def case_passes_against_the_repository_itself() -> None:
    output, code = run_tool_output([find_python(), str(LINT_SCRIPT), "--verbose"])
    assert_exit_code(
        0,
        f"the repository must read allocation counters only through AllocationCounter: {output}",
        code,
    )
    assert_true(re.search(r": [1-9]\d* file\(s\) scanned\.", output) is not None, output)


def main() -> int:
    print("== Allocation counter self-tests ==")
    run_cases(
        [
            (
                "Passes_WhenOnlyTheOwnerReadsACounter",
                case_passes_when_only_the_owner_reads_a_counter,
            ),
            (
                "Fails_OnAThreadByteReadInADotNetProbe",
                case_fails_on_a_thread_byte_read_in_a_dotnet_probe,
            ),
            ("Fails_OnATotalByteReadInAUnityTest", case_fails_on_a_total_byte_read_in_a_unity_test),
            (
                "Fails_OnTheProfilerMarkerOutsideTheOwner",
                case_fails_on_the_profiler_marker_outside_the_owner,
            ),
            ("Fails_OnACounterNamedInProse", case_fails_on_a_counter_named_in_prose),
            (
                "Fails_OnACopyThatSharesTheOwnerName",
                case_fails_on_a_copy_that_shares_the_owner_name,
            ),
            ("Ignores_TheMarkerNamedAsAUnit", case_ignores_the_marker_named_as_a_unit),
            ("Skips_BuildOutput", case_skips_build_output),
            (
                "Paths_CheckOnlyNamedFilesUnderTheRoots",
                case_paths_check_only_named_files_under_the_roots,
            ),
            ("Passes_AgainstTheRepositoryItself", case_passes_against_the_repository_itself),
        ]
    )
    failures = failure_count()
    if failures > 0:
        print(f"allocation-counter self-tests: {failures} failed")
        return 1
    print("allocation-counter self-tests: all passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
