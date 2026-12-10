#!/usr/bin/env python3
"""Contract tests for the weekly cross-platform tier workflow and runner (#191, A14)."""

from __future__ import annotations

import contextlib
import functools
import io
import json
import re
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from typing import TYPE_CHECKING, cast

if TYPE_CHECKING:
    from collections.abc import Callable

TESTS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TESTS_DIR.parent.parent
WORKFLOW = REPO_ROOT / ".github" / "workflows" / "cross-platform-tier-tests.yml"
LLM_LINT_WORKFLOW = REPO_ROOT / ".github" / "workflows" / "llm-lint.yml"
RUNNER = REPO_ROOT / ".net-tests" / "run_cross_platform_tiers.py"
HARNESS_SCOPE = REPO_ROOT / "scripts" / "harness_scope.py"

sys.path.insert(0, str(REPO_ROOT / ".net-tests"))
sys.dont_write_bytecode = True

import run_cross_platform_tiers as tiers  # noqa: E402 - the repository module is imported after its path is added.

EXPECTED_MATRIX: dict[tuple[str, str], str] = {
    ("linux", "x64"): "ubuntu-24.04",
    ("linux", "arm64"): "ubuntu-24.04-arm",
    ("windows", "x64"): "windows-2025",
    ("windows", "arm64"): "windows-11-arm",
    ("macos", "x64"): "macos-15-intel",
    ("macos", "arm64"): "macos-15",
}


def _expect_tier_error(body: Callable[[], object], expected_substring: str) -> str:
    try:
        body()
    except tiers.TierValidationError as error:
        message = str(error)
        assert expected_substring in message, (
            f"Expected {expected_substring!r} in error message, got: {message!r}"
        )
        return message
    raise AssertionError(f"Expected TierValidationError containing {expected_substring!r}.")


def _build_trx(
    *,
    tier1_count: int = 15,
    tier2_count: int = 39,
    name_prefix: str = "",
    include_control: bool = True,
    include_report_case: bool = True,
    report_stdout: str = (
        "CrossPlatformTier2: 39/39 bit-exact, 0 non-bit-exact. Non-bit-exact fixtures: none."
    ),
    failed_case: tuple[str, str, str] | None = None,
    skipped_case: str | None = None,
    duplicate_first_tier1: bool = False,
    zero_tests: bool = False,
) -> str:
    results: list[str] = []
    if not zero_tests:
        for index in range(tier1_count):
            t1_index = 0 if duplicate_first_tier1 and index == 1 else index
            results.append(
                f'    <UnitTestResult testName="{name_prefix}Tier1_tier1.fixture.{t1_index}" '
                f'outcome="Passed" />'
            )
        for index in range(tier2_count):
            name = f"{name_prefix}Tier2_effect.fixture.{index}"
            if failed_case is not None and index == 0:
                failed_name, outcome, message = failed_case
                results.append(
                    f'    <UnitTestResult testName="{name_prefix}{failed_name}" '
                    f'outcome="{outcome}">'
                    f"<Output><ErrorInfo><Message>{message}</Message></ErrorInfo></Output>"
                    f"</UnitTestResult>"
                )
            elif skipped_case is not None and index == 0:
                results.append(
                    f'    <UnitTestResult testName="{name_prefix}{skipped_case}" '
                    f'outcome="NotExecuted" />'
                )
            else:
                results.append(f'    <UnitTestResult testName="{name}" outcome="Passed" />')

        named = [
            "CatalogAndReferencesCoverEveryTierOneAndRegisteredNodeFixture",
            "OnlyA17FloatFeedbackFixturesCarryEditorExceptionBound",
            "DrumPatternWavRoundTripStaysWithinQuantizationAndTierTwoBound",
        ]
        if include_control:
            named.append("TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound")
        results.extend(
            f'    <UnitTestResult testName="{name_prefix}{test_name}" outcome="Passed" />'
            for test_name in named
        )
        if include_report_case:
            report_outcome = "Failed" if failed_case is not None else "Passed"
            error_xml = (
                "<ErrorInfo><Message>Fixture exceeded its Tier 2 bound.</Message></ErrorInfo>"
                if failed_case is not None
                else ""
            )
            results.append(
                f'    <UnitTestResult testName="{name_prefix}NonBitExactTierTwoFixturesAreReported" '
                f'outcome="{report_outcome}">'
                f"<Output><StdOut>{report_stdout}</StdOut>{error_xml}</Output>"
                f"</UnitTestResult>"
            )

    total = len(results)
    failed = sum(1 for item in results if 'outcome="Failed"' in item)
    not_executed = sum(1 for item in results if 'outcome="NotExecuted"' in item)
    passed = sum(1 for item in results if 'outcome="Passed"' in item)
    executed = total - not_executed
    body = "\n".join(results)
    return (
        '<?xml version="1.0" encoding="utf-8"?>\n'
        '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">\n'
        "  <ResultSummary>\n"
        f'    <Counters total="{total}" executed="{executed}" passed="{passed}" '
        f'failed="{failed}" error="0" timeout="0" aborted="0" inconclusive="0" '
        f'notRunnable="0" notExecuted="{not_executed}" />\n'
        "  </ResultSummary>\n"
        "  <Results>\n"
        f"{body}\n"
        "  </Results>\n"
        "</TestRun>\n"
    )


def _dotnet_info_sample(os_platform: str, rid: str, arch: str, sdk: str = "10.0.404") -> str:
    return (
        ".NET SDK:\n"
        f" Version:           {sdk}\n"
        " Commit:            2ab2854867\n\n"
        "Runtime Environment:\n"
        f" OS Platform: {os_platform}\n"
        f" RID:         {rid}\n\n"
        "Host:\n"
        "  Version:      10.0.15\n"
        f"  Architecture: {arch}\n"
        "  Commit:       8e0f8ed231\n"
    )


def _parse_matrix_entries(workflow_text: str) -> dict[tuple[str, str], str]:
    entries: dict[tuple[str, str], str] = {}
    blocks = re.findall(
        r"-\s+label:\s*([^\n]+)\n"
        r"\s+runner:\s*([^\n]+)\n"
        r"\s+os:\s*([^\n]+)\n"
        r"\s+arch:\s*([^\n]+)",
        workflow_text,
    )
    for _label, runner, os_name, arch in blocks:
        entries[(os_name.strip(), arch.strip())] = runner.strip()
    return entries


def _probe_harness_scope(*paths: str) -> dict[str, object]:
    completed = subprocess.run(
        [sys.executable, str(HARNESS_SCOPE), "probe", "--paths", ",".join(paths)],
        cwd=REPO_ROOT,
        capture_output=True,
        text=True,
        encoding="utf-8",
        check=True,
    )
    return cast("dict[str, object]", json.loads(completed.stdout))


class CrossPlatformWorkflowContractTests(unittest.TestCase):
    def test_workflow_targets_all_six_hosted_platforms_without_unity_license(self) -> None:
        assert WORKFLOW.is_file(), f"Missing workflow file: {WORKFLOW}"
        text = WORKFLOW.read_text(encoding="utf-8")

        assert re.search(r'(?m)^\s+schedule:\n(?:\s+#[^\n]*\n)*\s+-\s+cron:\s*"[^"]+"', text)
        assert re.search(r"(?m)^\s+workflow_dispatch:\s*$", text)
        assert re.search(r"(?m)^permissions:\n  contents: read\n", text)
        assert not re.findall(r"(?m)^\s+\w+:\s*write\b", text)
        assert re.search(r"(?m)^defaults:\n  run:\n    shell: bash\n", text)
        assert re.search(r"(?m)^concurrency:\n", text)

        non_comments = "\n".join(
            line for line in text.splitlines() if not line.lstrip().startswith("#")
        )
        assert len(re.findall(r"\bshell\s*:", non_comments)) == 1, (
            "Workflow must keep one top-level `shell: bash` default."
        )
        assert "fail-fast: false" in non_comments
        assert "persist-credentials: false" in non_comments
        assert ".net-tests/run_cross_platform_tiers.py" in non_comments
        assert '--expect-os "${{ matrix.os }}"' in non_comments
        assert '--expect-arch "${{ matrix.arch }}"' in non_comments
        assert "self-hosted" not in non_comments
        for forbidden in ("UNITY_", "BUILD_LOCK_", "game-ci"):
            assert forbidden not in non_comments

        matrix = _parse_matrix_entries(non_comments)
        assert matrix == EXPECTED_MATRIX, f"Unexpected matrix: {matrix}"

        uses_refs = re.findall(r"(?m)^\s+-?\s*uses:\s*([^\s#]+)", non_comments)
        assert len(uses_refs) >= 2
        for ref in uses_refs:
            assert re.search(r"^[^@]+@[0-9a-f]{40}$", ref), (
                f"Action reference must pin a 40-char commit SHA: {ref}"
            )

        job_timeout_match = re.search(r"(?m)^    timeout-minutes:\s*(\d+)\s*$", non_comments)
        assert job_timeout_match is not None, "Matrix job must declare timeout-minutes."
        job_timeout = int(job_timeout_match.group(1))
        step_timeouts = [
            int(value)
            for value in re.findall(r"(?m)^        timeout-minutes:\s*(\d+)\s*$", non_comments)
        ]
        assert len(step_timeouts) >= 3
        assert job_timeout > sum(step_timeouts), (
            f"Job timeout ({job_timeout}m) must exceed step timeout sum ({sum(step_timeouts)}m)."
        )

    def test_harness_scope_and_llm_lint_cover_runner_and_workflow(self) -> None:
        llm_lint_text = LLM_LINT_WORKFLOW.read_text(encoding="utf-8")
        assert llm_lint_text.count('".github/workflows/cross-platform-tier-tests.yml"') >= 2, (
            "llm-lint.yml must list cross-platform-tier-tests.yml under both push and pull_request."
        )

        runner_probe = _probe_harness_scope(".net-tests/run_cross_platform_tiers.py")
        runner_surface = cast("dict[str, bool]", runner_probe["surface"])
        assert runner_surface[".net-tests/run_cross_platform_tiers.py"] is True, runner_probe
        runner_selection = cast("dict[str, object]", runner_probe["selection"])
        assert runner_selection["names"] == ["test_cross_platform_tiers.py"], runner_probe

        workflow_probe = _probe_harness_scope(".github/workflows/cross-platform-tier-tests.yml")
        workflow_surface = cast("dict[str, bool]", workflow_probe["surface"])
        assert workflow_surface[".github/workflows/cross-platform-tier-tests.yml"] is True, (
            workflow_probe
        )
        workflow_selection = cast("dict[str, object]", workflow_probe["selection"])
        workflow_names = cast("list[str]", workflow_selection["names"])
        assert "test_cross_platform_tiers.py" in workflow_names, workflow_probe


class CrossPlatformTierRunnerTests(unittest.TestCase):
    def setUp(self) -> None:
        assert RUNNER.is_file(), f"Missing runner script: {RUNNER}"

    def test_dotnet_info_and_host_platform_verification(self) -> None:
        samples = (
            ("Linux", "linux-x64", "x64", "linux", "x64"),
            ("Linux", "ubuntu.24.04-x64", "x64", "linux", "x64"),
            ("Linux", "linux-arm64", "arm64", "linux", "arm64"),
            ("Windows", "win-x64", "x64", "windows", "x64"),
            ("Windows", "win-arm64", "arm64", "windows", "arm64"),
            ("Darwin", "osx-x64", "x64", "macos", "x64"),
            ("Darwin", "osx-arm64", "arm64", "macos", "arm64"),
        )
        for os_platform, rid, arch, expect_os, expect_arch in samples:
            info = tiers.parse_dotnet_info(_dotnet_info_sample(os_platform, rid, arch))
            tiers.verify_host_platform(
                info=info,
                python_os=os_platform,
                expect_os=expect_os,
                expect_arch=expect_arch,
            )

        _expect_tier_error(
            lambda: tiers.verify_host_platform(
                info=tiers.parse_dotnet_info(_dotnet_info_sample("Linux", "linux-x64", "x64")),
                python_os="Linux",
                expect_os="macos",
                expect_arch="x64",
            ),
            "OS",
        )
        _expect_tier_error(
            lambda: tiers.verify_host_platform(
                info=tiers.parse_dotnet_info(_dotnet_info_sample("Darwin", "osx-x64", "x64")),
                python_os="Darwin",
                expect_os="macos",
                expect_arch="arm64",
            ),
            "architecture",
        )
        _expect_tier_error(
            lambda: tiers.verify_host_platform(
                info=tiers.parse_dotnet_info(_dotnet_info_sample("Darwin", "osx-x64", "arm64")),
                python_os="Darwin",
                expect_os="macos",
                expect_arch="arm64",
            ),
            "RID",
        )
        _expect_tier_error(
            lambda: tiers.verify_host_platform(
                info=tiers.parse_dotnet_info(_dotnet_info_sample("Linux", "android-x64", "x64")),
                python_os="Linux",
                expect_os="linux",
                expect_arch="x64",
            ),
            "RID",
        )

    def test_trx_validation_passes_clean_fqn_and_non_bit_exact_within_bound(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            clean_path = Path(directory) / "clean.trx"
            clean_path.write_text(_build_trx(), encoding="utf-8")
            with contextlib.redirect_stdout(io.StringIO()) as captured:
                summary = tiers.validate_trx_report(
                    clean_path, configuration="Release", exit_code=0
                )
            assert "CrossPlatformTier2: 39/39 bit-exact" in captured.getvalue()
            assert summary.passed == 59
            assert summary.total == 59
            assert summary.tier1_count == 15
            assert summary.tier2_count == 39
            expected_clean = (
                "CrossPlatformTier2: 39/39 bit-exact, 0 non-bit-exact. "
                "Non-bit-exact fixtures: none."
            )
            assert summary.tier_two_report == (expected_clean,)

            fqn_path = Path(directory) / "fqn.trx"
            fqn_path.write_text(
                _build_trx(name_prefix="WallstopStudios.DxAudio.Tests.CrossPlatformTierTests."),
                encoding="utf-8",
            )
            with contextlib.redirect_stdout(io.StringIO()):
                fqn_summary = tiers.validate_trx_report(
                    fqn_path, configuration="Release", exit_code=0
                )
            assert fqn_summary.tier1_count == 15
            assert fqn_summary.tier2_count == 39

            non_exact_report = (
                "CrossPlatformTier2: 37/39 bit-exact, 2 non-bit-exact. Non-bit-exact fixtures:\n"
                "  - effect.phaser: hash=1111111111111111 (ref=2222222222222222) "
                "diff=12/480 maxDiff=2.235e-007 bound=9.537e-007\n"
                "  - effect.reverb: hash=3333333333333333 (ref=4444444444444444) "
                "diff=8/2400 maxDiff=1.192e-007 bound=9.537e-007"
            )
            non_exact_path = Path(directory) / "non_exact.trx"
            non_exact_path.write_text(_build_trx(report_stdout=non_exact_report), encoding="utf-8")
            with contextlib.redirect_stdout(io.StringIO()):
                non_exact = tiers.validate_trx_report(
                    non_exact_path, configuration="Debug", exit_code=0
                )
            assert len(non_exact.tier_two_report) == 3
            assert "effect.phaser" in non_exact.tier_two_report[1]

    def test_trx_validation_rejects_above_bound_failures_and_silent_skips(self) -> None:
        cases: tuple[tuple[str, str, int, str], ...] = (
            (
                "planted above-bound failure",
                _build_trx(
                    failed_case=(
                        "Tier2_effect.filter",
                        "Failed",
                        "Tier 2 fixture exceeded bound 9.537e-007: maxDiff=1.505e-006",
                    ),
                    report_stdout=(
                        "CrossPlatformTier2: 38/39 bit-exact, 1 non-bit-exact. "
                        "Non-bit-exact fixtures:\n"
                        "  - effect.filter: hash=aaaa (ref=bbbb) diff=480/480 "
                        "maxDiff=1.505e-006 bound=9.537e-007"
                    ),
                ),
                1,
                "Tier2_effect.filter [Failed]",
            ),
            (
                "non-Failed outcome (Error)",
                _build_trx(
                    failed_case=("Tier2_effect.filter", "Error", "Test host crashed"),
                ),
                1,
                "Tier2_effect.filter [Error]",
            ),
            ("zero tests matched", _build_trx(zero_tests=True), 0, "matched 0"),
            ("skipped test", _build_trx(skipped_case="Tier2_effect.filter"), 0, "not executed"),
            ("duplicate test names", _build_trx(duplicate_first_tier1=True), 0, "Duplicate"),
            ("missing positive control", _build_trx(include_control=False), 0, "required test"),
            ("missing report test", _build_trx(include_report_case=False), 0, "required test"),
            (
                "missing Tier 2 report line",
                _build_trx(report_stdout="no summary"),
                0,
                "CrossPlatformTier2:",
            ),
            ("too few Tier 1 cases", _build_trx(tier1_count=14), 0, "Tier 1"),
            ("too few Tier 2 cases", _build_trx(tier2_count=38), 0, "Tier 2"),
            ("nonzero exit despite clean TRX", _build_trx(), 1, "exited with code 1"),
            ("refused XML DOCTYPE", "<!DOCTYPE foo><TestRun />", 0, "DOCTYPE"),
            ("malformed XML", "<TestRun><broken>", 0, "Invalid TRX XML"),
            ("missing Counters element", "<TestRun><Results /></TestRun>", 0, "no Counters"),
            (
                "non-integer Counters",
                '<TestRun><ResultSummary><Counters total="abc" /></ResultSummary></TestRun>',
                0,
                "Non-integer Counter",
            ),
        )
        with tempfile.TemporaryDirectory() as directory:
            _expect_tier_error(
                functools.partial(
                    tiers.validate_trx_report,
                    Path(directory) / "does-not-exist.trx",
                    configuration="Release",
                    exit_code=1,
                ),
                "Missing TRX",
            )
            for index, (label, xml_text, exit_code, expected_text) in enumerate(cases):
                path = Path(directory) / f"case_{index}.trx"
                path.write_text(xml_text, encoding="utf-8")
                with self.subTest(case=label):
                    stdout_capture = io.StringIO()
                    with contextlib.redirect_stdout(stdout_capture):
                        _expect_tier_error(
                            functools.partial(
                                tiers.validate_trx_report,
                                path,
                                configuration="Release",
                                exit_code=exit_code,
                            ),
                            expected_text,
                        )
                    if label == "planted above-bound failure":
                        assert "effect.filter" in stdout_capture.getvalue()


if __name__ == "__main__":
    unittest.main()
