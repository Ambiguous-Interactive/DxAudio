#!/usr/bin/env python3
"""Pinned .NET SDK check self-tests (#244).

A fake dotnet on PATH acts like the real muxer. In a folder with a
``global.json`` it reports the pinned SDK when it has it, and fails when it
does not. Elsewhere it reports its newest SDK (the first one listed), or the
SDK that a ``global.json`` above the repository would pick. The cases cover
the pinned SDK, a newer SDK or an older band of the pinned major, a stale
SDK or a first-band preview first on PATH, an older SDK or none
picked above the repository, and no dotnet at all. A missing SDK prints the
installed SDKs on stdout and exits 155, as the .NET 10 muxer does, so a check
that ignores the exit code fails a case.
"""

from __future__ import annotations

import json
import os
import shlex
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
GLOBAL_JSON = REPO_ROOT / ".net-tests" / "global.json"
PINNED = str(json.loads(GLOBAL_JSON.read_text(encoding="utf-8"))["sdk"]["version"])
STALE = "9.0.306"
NEWER = "99.0.100"
# An older feature band of the pinned major runs the tools, and so does a preview of a later band, which runs on a
# released runtime. A first-band preview ships a preview runtime, which does not run them, in any major version.
PINNED_MAJOR = int(PINNED.split(".")[0])
SAME_MAJOR = f"{PINNED_MAJOR}.0.100"
LATER_BAND_PREVIEW = f"{PINNED_MAJOR}.0.500-preview.0.26101.1"
FIRST_BAND_PREVIEWS = (
    f"{PINNED_MAJOR}.0.100-rc.2.25502.107",
    f"{PINNED_MAJOR + 1}.0.100-rc.2.26502.1",
)

FAKE_DOTNET = """import json
import os
import sys
from pathlib import Path

installed = os.environ["FAKE_DOTNET_SDKS"].split(",")
pin = Path.cwd() / "global.json"


def missing():
    # Like the .NET 10 muxer: the installed SDKs go to stdout, the error to stderr, and the exit code is 155.
    for version in installed:
        print(f"{version} [/fake/sdk]")
    print("A compatible .NET SDK was not found.", file=sys.stderr)
    sys.exit(155)


if sys.argv[1:] != ["--version"]:
    sys.exit(2)
if pin.is_file():
    wanted = json.loads(pin.read_text(encoding="utf-8"))["sdk"]["version"]
    if wanted not in installed:
        missing()
    print(wanted)
else:
    picked = os.environ.get("FAKE_DOTNET_PICKED_ABOVE", installed[0])
    if picked == "MISSING":
        missing()
    print(picked)
"""


def install_fake_dotnet(root: Path) -> Path:
    """Write a fake dotnet into its own folder and return that folder."""
    folder = root / "bin"
    fixture = root / "fake_dotnet.py"
    write_fixture_file(root, fixture.name, FAKE_DOTNET)
    python = find_python()
    if os.name == "nt":
        write_fixture_file(folder, "dotnet.cmd", f'@"{python}" "{fixture}" %*\r\n')
    else:
        # A `#!` line ends the interpreter at the first space, so a shell launcher quotes both paths.
        launcher = f'#!/bin/sh\nexec {shlex.quote(python)} {shlex.quote(str(fixture))} "$@"\n'
        write_fixture_file(folder, "dotnet", launcher)
        (folder / "dotnet").chmod(0o755)
    return folder


def run_check(
    sdks: tuple[str, ...], picked_above: str | None = None, *, with_dotnet: bool = True
) -> tuple[list[str], int, str]:
    """Run the check with only a fake dotnet on PATH, and return its lines, exit code and PATH."""
    root = new_temp_root(prefix="dotnet-sdk-")
    try:
        path = str(install_fake_dotnet(root)) if with_dotnet else str(root)
        env = dict(os.environ, PATH=path, FAKE_DOTNET_SDKS=",".join(sdks))
        if picked_above is not None:
            env["FAKE_DOTNET_PICKED_ABOVE"] = picked_above
        output, exit_code = run_tool_output([find_python(), str(CHECK_SCRIPT)], env=env)
    finally:
        remove_temp_root(root)
    return output.strip().splitlines(), exit_code, path


def case_passes_when_the_dotnet_on_path_runs_the_pinned_sdk() -> None:
    lines, exit_code, _ = run_check((PINNED,))
    assert_exit_code(0, f"the pinned SDK must pass: {lines}", exit_code)
    assert_true(
        len(lines) == 1 and PINNED in lines[0], f"the pass must name the pinned SDK: {lines}"
    )


def case_passes_when_the_root_sdk_has_the_pinned_major_or_newer() -> None:
    # The tools need only the pinned major, so the check passes without the pinned SDK too: CI runner images pick their
    # newest SDK at the root. The analysis, which builds under global.json, reports a missing pinned SDK itself.
    for sdks in ((NEWER, PINNED), (NEWER,), (SAME_MAJOR,), (LATER_BAND_PREVIEW, PINNED)):
        lines, exit_code, _ = run_check(sdks)
        assert_exit_code(0, f"the root SDK {sdks[0]} must pass: {lines}", exit_code)
        assert_true(
            len(lines) == 1 and sdks[0] in lines[0], f"the pass must name the root SDK: {lines}"
        )


def case_names_both_versions_when_another_sdk_is_first_on_path() -> None:
    lines, exit_code, path = run_check((STALE,))
    assert_exit_code(1, f"a stale SDK must fail: {lines}", exit_code)
    assert_true(len(lines) == 1, f"the failure must be one line: {lines}")
    line = lines[0]
    assert_true(f"runs SDK {STALE}" in line, f"the line must name the active SDK: {line}")
    assert_true(f"pins SDK {PINNED}" in line, f"the line must name the pinned SDK: {line}")
    assert_true(path in line, f"the line must name the dotnet it found: {line}")
    assert_true("Rebuild the devcontainer" in line, f"the line must name the fix: {line}")


def case_names_the_root_sdk_when_a_global_json_above_picks_an_older_one() -> None:
    lines, exit_code, _ = run_check((PINNED, STALE), picked_above=STALE)
    assert_exit_code(1, f"an older SDK at the repository root must fail: {lines}", exit_code)
    assert_true(len(lines) == 1, f"the failure must be one line: {lines}")
    line = lines[0]
    assert_true(f"has SDK {PINNED}" in line, f"the line must name the pinned SDK: {line}")
    assert_true(
        f"picks SDK {STALE} at the repository root" in line,
        f"the line must name the root SDK: {line}",
    )
    assert_true("global.json above the repository" in line, f"the line must name the cause: {line}")


def case_names_no_root_sdk_when_a_global_json_above_picks_a_missing_one() -> None:
    lines, exit_code, _ = run_check((PINNED,), picked_above="MISSING")
    assert_exit_code(1, f"no SDK at the repository root must fail: {lines}", exit_code)
    assert_true(len(lines) == 1, f"the failure must be one line: {lines}")
    assert_true(
        "picks SDK none at the repository root" in lines[0], f"the line must say no SDK: {lines[0]}"
    )


def case_names_both_versions_when_a_first_band_preview_runs_the_tools() -> None:
    for preview in FIRST_BAND_PREVIEWS:
        for sdks in ((preview,), (preview, PINNED)):
            lines, exit_code, _ = run_check(sdks)
            assert_exit_code(1, f"a first-band preview must fail with {sdks}: {lines}", exit_code)
            assert_true(len(lines) == 1, f"the failure must be one line: {lines}")
            line = lines[0]
            assert_true(
                f"picks preview SDK {preview}" in line, f"the line must name the preview: {line}"
            )
            assert_true(f"pins SDK {PINNED}" in line, f"the line must name the pinned SDK: {line}")
            assert_true(
                "whose newest SDK is a release" in line, f"the line must name the fix: {line}"
            )


def case_names_the_pin_when_no_dotnet_is_on_path() -> None:
    lines, exit_code, _ = run_check((PINNED,), with_dotnet=False)
    assert_exit_code(1, f"a missing dotnet must fail: {lines}", exit_code)
    assert_true(len(lines) == 1, f"the failure must be one line: {lines}")
    assert_true(
        "No dotnet is on PATH" in lines[0] and f"pins SDK {PINNED}" in lines[0],
        f"the line must name the missing dotnet and the pin: {lines[0]}",
    )


def main() -> int:
    print("== Pinned .NET SDK check self-tests ==")

    run_case(
        "Passes_WhenTheDotnetOnPathRunsThePinnedSdk",
        case_passes_when_the_dotnet_on_path_runs_the_pinned_sdk,
    )
    run_case(
        "Passes_WhenTheRootSdkHasThePinnedMajorOrNewer",
        case_passes_when_the_root_sdk_has_the_pinned_major_or_newer,
    )
    run_case(
        "NamesBothVersions_WhenAnotherSdkIsFirstOnPath",
        case_names_both_versions_when_another_sdk_is_first_on_path,
    )
    run_case(
        "NamesTheRootSdk_WhenAGlobalJsonAbovePicksAnOlderOne",
        case_names_the_root_sdk_when_a_global_json_above_picks_an_older_one,
    )
    run_case(
        "NamesNoRootSdk_WhenAGlobalJsonAbovePicksAMissingOne",
        case_names_no_root_sdk_when_a_global_json_above_picks_a_missing_one,
    )
    run_case(
        "NamesBothVersions_WhenAFirstBandPreviewRunsTheTools",
        case_names_both_versions_when_a_first_band_preview_runs_the_tools,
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
