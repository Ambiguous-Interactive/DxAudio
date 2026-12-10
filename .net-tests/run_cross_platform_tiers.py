#!/usr/bin/env python3
"""Run CrossPlatformTierTests on plain .NET and verify host OS/architecture and TRX output."""

from __future__ import annotations

import argparse
import os
import platform
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
from dataclasses import dataclass
from pathlib import Path

ROOT = Path(__file__).resolve().parent
TESTS_PROJECT = Path("DxAudio.Tests.csproj")
TIER_FILTER = "FullyQualifiedName~WallstopStudios.DxAudio.Tests.CrossPlatformTierTests"
FIXTURE_PREFIX = "WallstopStudios.DxAudio.Tests.CrossPlatformTierTests."
TIER_TWO_REPORT_CASE = "NonBitExactTierTwoFixturesAreReported"
TIER_TWO_REPORT_PREFIX = "CrossPlatformTier2:"
MIN_TIER_ONE_CASES = 15
MIN_TIER_TWO_CASES = 39
REQUIRED_TESTS: tuple[str, ...] = (
    "CatalogAndReferencesCoverEveryTierOneAndRegisteredNodeFixture",
    "OnlyA17FloatFeedbackFixturesCarryEditorExceptionBound",
    "DrumPatternWavRoundTripStaysWithinQuantizationAndTierTwoBound",
    TIER_TWO_REPORT_CASE,
    "TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound",
)
RID_OS_PREFIX: dict[str, tuple[str, ...]] = {
    "linux": (
        "linux-",
        "ubuntu",
        "debian",
        "alpine",
        "fedora",
        "rhel",
        "centos",
        "opensuse",
        "sles",
        "arch",
        "rocky",
        "almalinux",
        "ol.",
        "azurelinux",
        "mariner",
    ),
    "windows": ("win-",),
    "macos": ("osx-",),
}


class TierValidationError(RuntimeError):
    """Raised when host verification, test execution, or TRX validation fails."""


@dataclass(frozen=True)
class DotnetHostInfo:
    """Host metadata parsed from `dotnet --info`."""

    sdk_version: str
    os_platform: str
    rid: str
    host_arch: str


@dataclass(frozen=True)
class TierRunSummary:
    """Validated summary of one `CrossPlatformTierTests` configuration run."""

    configuration: str
    total: int
    passed: int
    tier1_count: int
    tier2_count: int
    tier_two_report: tuple[str, ...]


def normalize_os(value: str) -> str:
    """Normalize an OS name to `linux`, `windows`, or `macos`."""
    lowered = value.strip().lower()
    if lowered == "linux":
        return "linux"
    if lowered in ("windows", "win", "win32"):
        return "windows"
    if lowered in ("darwin", "macos", "osx"):
        return "macos"
    raise TierValidationError(f"Unsupported OS name: {value!r}.")


def normalize_arch(value: str) -> str:
    """Normalize a CPU architecture name to `x64` or `arm64`."""
    lowered = value.strip().lower()
    if lowered in ("x64", "x86_64", "amd64"):
        return "x64"
    if lowered in ("arm64", "aarch64"):
        return "arm64"
    raise TierValidationError(f"Unsupported CPU architecture: {value!r}.")


def parse_dotnet_info(output: str) -> DotnetHostInfo:
    """Extract SDK version, OS platform, RID, and Host architecture from `dotnet --info`."""
    section = ""
    sdk_version = ""
    os_platform = ""
    rid = ""
    host_arch = ""
    for raw_line in output.splitlines():
        stripped = raw_line.strip()
        if not stripped:
            continue
        if not raw_line.startswith(" ") and stripped.endswith(":"):
            section = stripped[:-1]
            continue
        if ":" not in stripped:
            continue
        key, _, value = stripped.partition(":")
        key = key.strip()
        value = value.strip()
        if section == ".NET SDK" and key == "Version" and not sdk_version:
            sdk_version = value
        elif section == "Runtime Environment" and key == "OS Platform" and not os_platform:
            os_platform = value
        elif section == "Runtime Environment" and key == "RID" and not rid:
            rid = value
        elif section == "Host" and key == "Architecture" and not host_arch:
            host_arch = value

    missing = [
        name
        for name, val in (
            ("SDK Version", sdk_version),
            ("OS Platform", os_platform),
            ("RID", rid),
            ("Host Architecture", host_arch),
        )
        if not val
    ]
    if missing:
        raise TierValidationError(f"`dotnet --info` did not report {', '.join(missing)}.\n{output}")
    return DotnetHostInfo(
        sdk_version=sdk_version,
        os_platform=os_platform,
        rid=rid,
        host_arch=host_arch,
    )


def verify_host_platform(
    *,
    info: DotnetHostInfo,
    python_os: str,
    expect_os: str | None,
    expect_arch: str | None,
) -> None:
    """Fail if the host OS, .NET Host architecture, or RID does not match expectations."""
    actual_py_os = normalize_os(python_os)
    actual_dotnet_os = normalize_os(info.os_platform)
    actual_arch = normalize_arch(info.host_arch)
    rid_lower = info.rid.strip().lower()

    if expect_os is not None:
        expected_os = normalize_os(expect_os)
        if actual_py_os != expected_os or actual_dotnet_os != expected_os:
            raise TierValidationError(
                f"Expected OS {expected_os}, got python={actual_py_os} dotnet={actual_dotnet_os}."
            )
        expected_prefixes = RID_OS_PREFIX[expected_os]
        if not rid_lower.startswith(expected_prefixes):
            raise TierValidationError(
                f"Expected RID starting with one of {expected_prefixes!r}, got {info.rid!r}."
            )

    if expect_arch is not None:
        expected_arch = normalize_arch(expect_arch)
        if actual_arch != expected_arch:
            raise TierValidationError(
                f"Expected .NET host architecture {expected_arch}, got {actual_arch} "
                f"(RID={info.rid})."
            )
        expected_suffix = f"-{expected_arch}"
        if not rid_lower.endswith(expected_suffix):
            raise TierValidationError(
                f"Expected RID ending with {expected_suffix!r}, got {info.rid!r}."
            )


def _local_name(tag: str) -> str:
    return tag.rsplit("}", 1)[-1]


def _case_name(test_name: str) -> str:
    return test_name.removeprefix(FIXTURE_PREFIX)


def _extract_tier_two_report(results: list[ET.Element]) -> tuple[str, ...]:
    for result in results:
        if _case_name(result.get("testName", "")) != TIER_TWO_REPORT_CASE:
            continue
        lines: list[str] = []
        for node in result.iter():
            if _local_name(node.tag) != "StdOut":
                continue
            text = "".join(node.itertext())
            recording = False
            for line in text.splitlines():
                if line.startswith(TIER_TWO_REPORT_PREFIX):
                    recording = True
                    lines.append(line)
                elif recording and line.startswith("  - "):
                    lines.append(line)
                elif recording:
                    recording = False
        if lines:
            return tuple(lines)
    return ()


def _format_failure_details(results: list[ET.Element]) -> list[str]:
    details: list[str] = []
    for result in results:
        outcome = result.get("outcome", "")
        if outcome in ("Passed", "NotExecuted"):
            continue
        name = result.get("testName", "<unnamed>")
        message = ""
        for node in result.iter():
            if _local_name(node.tag) == "Message":
                message = " ".join("".join(node.itertext()).split())
                break
        label = f"{name} [{outcome or 'Unknown'}]"
        details.append(f"{label}: {message}" if message else label)
    return details


def _parse_counter(counters: ET.Element, name: str, *, configuration: str, path: Path) -> int:
    raw = counters.get(name, "0")
    try:
        return int(raw)
    except ValueError as error:
        raise TierValidationError(
            f"[{configuration}] Non-integer Counter {name}={raw!r} in {path}."
        ) from error


def validate_trx_report(path: Path, *, configuration: str, exit_code: int) -> TierRunSummary:
    """Validate a VSTest TRX file from `CrossPlatformTierTests` and return its summary."""
    if not path.is_file():
        raise TierValidationError(
            f"[{configuration}] Missing TRX results file at {path} (exit code {exit_code})."
        )
    text = path.read_text(encoding="utf-8")
    upper = text.upper()
    if "<!DOCTYPE" in upper or "<!ENTITY" in upper:
        raise TierValidationError(f"[{configuration}] Refused XML with DOCTYPE/ENTITY in {path}.")
    try:
        root = ET.fromstring(text)  # noqa: S314 - trusted VSTest TRX emitted by dotnet test; DOCTYPE/ENTITY refused above.
    except ET.ParseError as error:
        raise TierValidationError(
            f"[{configuration}] Invalid TRX XML in {path}: {error}"
        ) from error

    counters = next((node for node in root.iter() if _local_name(node.tag) == "Counters"), None)
    if counters is None:
        raise TierValidationError(f"[{configuration}] TRX file {path} has no Counters element.")

    total = _parse_counter(counters, "total", configuration=configuration, path=path)
    executed = _parse_counter(counters, "executed", configuration=configuration, path=path)
    passed = _parse_counter(counters, "passed", configuration=configuration, path=path)
    failed = _parse_counter(counters, "failed", configuration=configuration, path=path)
    not_executed = _parse_counter(counters, "notExecuted", configuration=configuration, path=path)

    results = [node for node in root.iter() if _local_name(node.tag) == "UnitTestResult"]
    report = _extract_tier_two_report(results)
    for line in report:
        print(f"[{configuration}] {line}", flush=True)

    if total == 0 or not results:
        raise TierValidationError(
            f"[{configuration}] CrossPlatformTierTests matched 0 tests (exit code {exit_code})."
        )

    failure_details = _format_failure_details(results)
    if failed > 0 or failure_details or exit_code != 0:
        detail_text = "; ".join(failure_details) if failure_details else "no failed case message"
        raise TierValidationError(
            f"[{configuration}] CrossPlatformTierTests failed (exited with code {exit_code}, "
            f"failed={failed}, passed={passed}/{total}): {detail_text}"
        )

    if not_executed > 0 or executed != total or passed != total:
        raise TierValidationError(
            f"[{configuration}] CrossPlatformTierTests had not executed or non-passing cases "
            f"(passed={passed}, executed={executed}, notExecuted={not_executed}, total={total})."
        )

    if len(results) != total or any(node.get("outcome") != "Passed" for node in results):
        raise TierValidationError(
            f"[{configuration}] TRX UnitTestResult list ({len(results)}) did not match passing "
            f"total ({total})."
        )

    passed_names = {
        _case_name(node.get("testName", "")) for node in results if node.get("outcome") == "Passed"
    }
    if len(passed_names) != total or "" in passed_names:
        raise TierValidationError(
            f"[{configuration}] Duplicate or empty test names in TRX "
            f"({len(passed_names)} unique for {total} results)."
        )
    missing_required = [name for name in REQUIRED_TESTS if name not in passed_names]
    if missing_required:
        raise TierValidationError(
            f"[{configuration}] CrossPlatformTierTests missed required test(s): "
            f"{', '.join(missing_required)}."
        )

    tier1_count = sum(1 for name in passed_names if name.startswith("Tier1_"))
    tier2_count = sum(1 for name in passed_names if name.startswith("Tier2_"))
    if tier1_count < MIN_TIER_ONE_CASES:
        raise TierValidationError(
            f"[{configuration}] Expected at least {MIN_TIER_ONE_CASES} Tier 1 cases, "
            f"ran {tier1_count}."
        )
    if tier2_count < MIN_TIER_TWO_CASES:
        raise TierValidationError(
            f"[{configuration}] Expected at least {MIN_TIER_TWO_CASES} Tier 2 cases, "
            f"ran {tier2_count}."
        )
    if not report:
        raise TierValidationError(
            f"[{configuration}] Missing {TIER_TWO_REPORT_PREFIX} report in {TIER_TWO_REPORT_CASE}."
        )

    return TierRunSummary(
        configuration=configuration,
        total=total,
        passed=passed,
        tier1_count=tier1_count,
        tier2_count=tier2_count,
        tier_two_report=report,
    )


def _dotnet_executable() -> str:
    executable = shutil.which("dotnet")
    if executable is None:
        raise TierValidationError("The .NET SDK is required to run CrossPlatformTierTests.")
    return str(Path(executable).resolve())


def _run_dotnet(
    *args: str,
    env: dict[str, str],
    capture_output: bool = False,
    check: bool = True,
) -> subprocess.CompletedProcess[str]:
    return subprocess.run(  # noqa: S603 - SDK resolved from PATH and fixed test arguments.
        [_dotnet_executable(), *args],
        cwd=ROOT,
        env=env,
        capture_output=capture_output,
        text=True,
        encoding="utf-8",
        errors="replace",
        check=check,
    )


def run_suite(
    *,
    expect_os: str | None,
    expect_arch: str | None,
    configurations: tuple[str, ...],
    no_restore: bool,
) -> list[TierRunSummary]:
    """Verify host OS/arch and run `CrossPlatformTierTests` for each configuration."""
    env = dict(os.environ)
    env["DOTNET_CLI_UI_LANGUAGE"] = "en"
    info_result = _run_dotnet("--info", env=env, capture_output=True, check=True)
    host_info = parse_dotnet_info(info_result.stdout)
    verify_host_platform(
        info=host_info,
        python_os=platform.system(),
        expect_os=expect_os,
        expect_arch=expect_arch,
    )
    print(
        f"Host verified: os={normalize_os(host_info.os_platform)} "
        f"dotnet_arch={normalize_arch(host_info.host_arch)} rid={host_info.rid} "
        f"sdk={host_info.sdk_version} python={platform.python_version()} "
        f"machine={platform.machine()}",
        flush=True,
    )

    if not no_restore:
        _run_dotnet("restore", str(TESTS_PROJECT), "--locked-mode", "-warnaserror", env=env)

    summaries: list[TierRunSummary] = []
    with tempfile.TemporaryDirectory(prefix="dxaudio-cross-platform-tiers-") as temp_dir:
        results_dir = Path(temp_dir) / "trx"
        vstest_dir = Path(temp_dir) / "vstest"
        results_dir.mkdir()
        vstest_dir.mkdir()
        run_env = {**env, "VSTEST_ARTIFACTS_DIRECTORY": str(vstest_dir)}
        for configuration in configurations:
            trx_name = f"cross-platform-{configuration.lower()}.trx"
            completed = _run_dotnet(
                "test",
                str(TESTS_PROJECT),
                "-c",
                configuration,
                "--no-restore",
                "-warnaserror",
                f"-p:DxAudioPython={sys.executable}",
                "--filter",
                TIER_FILTER,
                "--results-directory",
                str(results_dir),
                "--logger",
                f"trx;LogFileName={trx_name}",
                env=run_env,
                check=False,
            )
            summary = validate_trx_report(
                results_dir / trx_name,
                configuration=configuration,
                exit_code=completed.returncode,
            )
            print(
                f"[{configuration}] CrossPlatformTierTests passed: "
                f"{summary.passed}/{summary.total} "
                f"({summary.tier1_count} Tier 1, {summary.tier2_count} Tier 2).",
                flush=True,
            )
            summaries.append(summary)
    return summaries


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument(
        "--expect-os",
        choices=("linux", "windows", "macos"),
        help="fail unless the host OS and .NET RID match this OS",
    )
    parser.add_argument(
        "--expect-arch",
        choices=("x64", "arm64"),
        help="fail unless the .NET host architecture and RID match this architecture",
    )
    parser.add_argument(
        "--configuration",
        dest="configurations",
        action="append",
        choices=("Release", "Debug"),
        help="build configuration to run (defaults to Release and Debug)",
    )
    parser.add_argument(
        "--no-restore",
        action="store_true",
        help="skip `dotnet restore` before running tests",
    )
    options = parser.parse_args(argv)
    configurations: tuple[str, ...] = (
        tuple(options.configurations) if options.configurations else ("Release", "Debug")
    )
    try:
        run_suite(
            expect_os=options.expect_os,
            expect_arch=options.expect_arch,
            configurations=configurations,
            no_restore=options.no_restore,
        )
    except (TierValidationError, subprocess.CalledProcessError) as error:
        print(f"ERROR: {error}", file=sys.stderr, flush=True)
        return 1
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
