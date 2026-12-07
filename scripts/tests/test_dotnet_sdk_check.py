#!/usr/bin/env python3
"""Pinned .NET SDK check self-tests (#244).

A fake dotnet on PATH acts like the real muxer: outside a folder with a
``global.json`` it reports its one SDK, and inside one that pins another SDK
it fails. The cases cover the pinned SDK, a stale SDK first on PATH, and no
dotnet at all.
"""

from __future__ import annotations

import json
import os
import sys
from pathlib import Path

sys.dont_write_bytecode = True

from _test_helpers import (  # noqa: E402 - helpers are imported after the bytecode policy is set.
    assert_exit_code,
    assert_true,
    failure_count,
    find_python,
    new_temp_root,
    remove_temp_root,
    run_case,
    run_tool_output,
    write_fixture_file,
)

TESTS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TESTS_DIR.parent.parent
CHECK_SCRIPT = REPO_ROOT / "scripts" / "dotnet_sdk_check.py"
PINNED = str(
    json.loads((REPO_ROOT / ".net-tests" / "global.json").read_text(encoding="utf-8"))["sdk"][
        "version"
    ]
)
STALE = "9.0.306"

FAKE_DOTNET = """import json
import os
import sys
from pathlib import Path

installed = os.environ["FAKE_DOTNET_SDK"]
pin = Path.cwd() / "global.json"
if sys.argv[1:] != ["--version"]:
    sys.exit(2)
if pin.is_file() and json.loads(pin.read_text(encoding="utf-8"))["sdk"]["version"] != installed:
    print("A compatible .NET SDK was not found.", file=sys.stderr)
    sys.exit(145)
print(installed)
"""


def install_fake_dotnet(root: Path) -> Path:
    """Write a fake dotnet into its own folder and return that folder."""
    folder = root / "bin"
    write_fixture_file(root, "fake_dotnet.py", FAKE_DOTNET)
    python = find_python()
    if os.name == "nt":
        write_fixture_file(folder, "dotnet.cmd", f'@"{python}" "{root / "fake_dotnet.py"}" %*\r\n')
    else:
        write_fixture_file(folder, "dotnet", f"#!{python}\n" + FAKE_DOTNET)
        (folder / "dotnet").chmod(0o755)
    return folder


def run_check(path: str, sdk: str) -> tuple[list[str], int]:
    """Run the check with only the given PATH, and return its output lines and exit code."""
    env = dict(os.environ, PATH=path, FAKE_DOTNET_SDK=sdk)
    output, exit_code = run_tool_output([find_python(), str(CHECK_SCRIPT)], env=env)
    return output.strip().splitlines(), exit_code


def case_passes_when_the_dotnet_on_path_runs_the_pinned_sdk() -> None:
    root = new_temp_root(prefix="dotnet-sdk-pinned-")
    try:
        lines, exit_code = run_check(str(install_fake_dotnet(root)), PINNED)
        assert_exit_code(0, f"the pinned SDK must pass: {lines}", exit_code)
        assert_true(
            len(lines) == 1 and PINNED in lines[0], f"the pass must name the pinned SDK: {lines}"
        )
    finally:
        remove_temp_root(root)


def case_names_both_versions_when_another_sdk_is_first_on_path() -> None:
    root = new_temp_root(prefix="dotnet-sdk-stale-")
    try:
        folder = install_fake_dotnet(root)
        lines, exit_code = run_check(str(folder), STALE)
        assert_exit_code(1, f"a stale SDK must fail: {lines}", exit_code)
        assert_true(len(lines) == 1, f"the failure must be one line: {lines}")
        line = lines[0]
        assert_true(f"runs SDK {STALE}" in line, f"the line must name the active SDK: {line}")
        assert_true(f"pins SDK {PINNED}" in line, f"the line must name the pinned SDK: {line}")
        assert_true(str(folder) in line, f"the line must name the dotnet it found: {line}")
        assert_true("Rebuild the devcontainer" in line, f"the line must name the fix: {line}")
    finally:
        remove_temp_root(root)


def case_names_the_pin_when_no_dotnet_is_on_path() -> None:
    root = new_temp_root(prefix="dotnet-sdk-missing-")
    try:
        lines, exit_code = run_check(str(root), PINNED)
        assert_exit_code(1, f"a missing dotnet must fail: {lines}", exit_code)
        assert_true(len(lines) == 1, f"the failure must be one line: {lines}")
        assert_true(
            "No dotnet is on PATH" in lines[0] and f"pins SDK {PINNED}" in lines[0],
            f"the line must name the missing dotnet and the pin: {lines[0]}",
        )
    finally:
        remove_temp_root(root)


def main() -> int:
    print("== Pinned .NET SDK check self-tests ==")

    run_case(
        "Passes_WhenTheDotnetOnPathRunsThePinnedSdk",
        case_passes_when_the_dotnet_on_path_runs_the_pinned_sdk,
    )
    run_case(
        "NamesBothVersions_WhenAnotherSdkIsFirstOnPath",
        case_names_both_versions_when_another_sdk_is_first_on_path,
    )
    run_case("NamesThePin_WhenNoDotnetIsOnPath", case_names_the_pin_when_no_dotnet_is_on_path)

    failures = failure_count()
    if failures > 0:
        print(f"dotnet SDK check self-tests: {failures} failed")
        return 1
    print("dotnet SDK check self-tests: all passed")
    return 0


if __name__ == "__main__":
    sys.exit(main())
