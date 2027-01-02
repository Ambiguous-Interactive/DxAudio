#!/usr/bin/env python3
# /// script
# requires-python = ">=3.11"
# dependencies = []
# ///
"""Validate DxAudio in a disposable Unity project.

This is the typed-Python replacement for the Windows-only validation
scripts (issue #120). It creates a minimal Unity project that references a
staged package, runs the EditMode suite, and validates the exact result
shape. The optional integrations are enabled with ``--dxmessaging-version``
and ``--with-unity-helpers`` and kept apart by ``--label``.

The ``concurrent`` command activates the Unity license once, then runs the
EditMode suite with and without the optional integration at the same time,
each in its own project, and prints each run's output in its own group. With
``--webgl-build`` it also builds the WebGL player alongside them; a failed
build fails only its step output, not the command. It writes each run's
outcome to the step outputs. The ``activate`` command runs only that
activation. ``run --il2cpp-allocations`` builds the allocation tests into a
Windows x64 IL2CPP development player, runs it headless, and requires every
case and positive control to pass (#272). ``run --android-build`` builds the
smoke scene into an Android ARMv7 IL2CPP APK and requires IL2CPP native code
for armeabi-v7a alone (#191).

The ``tail`` command prints a redacted log tail and the failed NUnit cases
for a run. It is safe to call from a ``failure()`` step, which a regular
step cannot do because a timed-out step never reaches its own handler.
The ``drive`` command serves a ``--webgl-build`` output in a disposable copy,
opens it in headless Chromium with autoplay lifted, and judges the Web Audio
report the injected shim records.

Examples::

    uv run --no-project scripts/unity/unity_validation.py run
    uv run --no-project scripts/unity/unity_validation.py concurrent --dxmessaging-version 3.3.0
    uv run --no-project scripts/unity/unity_validation.py run --archive-smoke
    uv run --no-project scripts/unity/unity_validation.py run --il2cpp-allocations --label il2cpp
    uv run --no-project scripts/unity/unity_validation.py run --android-build --label android
    uv run --no-project scripts/unity/unity_validation.py run --graph-canvas-capture
    uv run --no-project scripts/unity/unity_validation.py tail
"""

from __future__ import annotations

import argparse
import contextlib
import csv
import ctypes
import hashlib
import html
import io
import itertools
import json
import math
import os
import re
import shutil
import signal
import struct
import subprocess
import sys
import time
import xml.etree.ElementTree as ET
import zipfile
import zlib
from dataclasses import dataclass, field
from datetime import UTC, datetime
from pathlib import Path
from typing import TYPE_CHECKING, NamedTuple, cast

if TYPE_CHECKING:
    from collections.abc import Callable, Iterable, Sequence

import doc_examples
import editor_workers
import webgl_drive
import webgl_engines

TOOLING_ROOT = Path(__file__).resolve().parents[2]
UNITY_VERSION_PATTERN = re.compile(r"^\d+\.\d+\.\d+f\d+$")
LABEL_PATTERN = re.compile(r"^[A-Za-z0-9-]+$")
COUNT_PATTERN = re.compile(r"^[0-9]{1,9}$")
MAX_RESULT_BYTES = 64 * 1024 * 1024
# One activation, with its retries for a seat that the last holder has not yet given back.
ACTIVATION_SECONDS = 600.0
# The concurrent runs, after the activation. Each run's editor stops itself after 2400 s.
CONCURRENT_SECONDS = 2700.0
# How long a stopped run gets to stop its editor before it is killed.
STOP_SECONDS = 10.0
CREDENTIALS = ("UNITY_SERIAL", "UNITY_EMAIL", "UNITY_PASSWORD")
COMPLETION_PATTERN = re.compile(
    r"^Test run completed\. Exiting with code (?P<code>[0-9]{1,3})(?:[ .(][^\r\n]*)?$"
)
EDIT_MODE_RUN = "WallstopStudios.DxAudio.Validation.EditModeRun.Run"
WORKER_READY = re.compile(
    r"EditMode ready after [0-9]+[.,][0-9]{3} seconds\. Standby: ([0-9]{1,9})\."
)
WORKER_RECEIPT = re.compile(
    r"Test run completed\. Exiting with code 0\. Import workers idle\. Standby: ([0-9]{1,9})\."
)
ANALYZER_FAILURE_PATTERN = re.compile(r"\b(?:AD0001|AD0002|CS8032|CS8034|CS9057)\b")
ACTIVATION_TRANSIENT_PATTERN = re.compile(
    r"(?im)Licensing::[^\r\n]*(?:\b20111\b|maximum number of activations)"
)
ACTIVATION_PERMANENT_PATTERN = re.compile(r"(?im)Licensing::[^\r\n]*(?:\b20113\b|serial expired)")
STARTUP_PATTERN = re.compile(
    r"(?m)^(?:Application\.AssetDatabase Initial Refresh Start|\[ScriptCompilation\]|"
    r"Test run completed\.|DxAudio .*validation passed\.)"
)
PRIVATE_KEY_PATTERN = re.compile(
    r"(?m)-----BEGIN [^\r\n-]*PRIVATE KEY-----\r?\n"
    r"(?:[A-Za-z0-9+/=]+\r?\n)*"
    r"(?:-----END [^\r\n-]*PRIVATE KEY-----|[A-Za-z0-9+/=]+$)?"
)
CONTROL_PATTERN = re.compile(r"[\x00-\x08\x0B\x0C\x0E-\x1F\x7F]|\r(?!\n)")
WHITESPACE_PATTERN = re.compile(r"\s+")
TOKEN_PATTERN = re.compile(
    r"(?i)\b(?:SC-[A-Za-z0-9-]{8,}|gh[pousr]_[A-Za-z0-9_]{16,}|"
    r"github_pat_[A-Za-z0-9_]{16,}|(?:AKIA|ASIA)[A-Z0-9]{16})\b"
)
LICENSE_ID_PATTERN = re.compile(r'(?i)(<License\s+id=")[^"]+(")')
BEARER_PATTERN = re.compile(
    r"(?i)(\b(?:Authorization:\s*(?:Bearer|Basic)|Successfully updated the access token|"
    r"Access token\s*[:=])[^\S\r\n]*[\"']?)[A-Za-z0-9_+/=.\-]{5,}"
)
ASSIGNMENT_PATTERN = re.compile(
    r"(?i)(\b(?:UNITY_SERIAL|UNITY_EMAIL|UNITY_PASSWORD|GITHUB_TOKEN|API_KEY)\s*=|"
    r"-(?:serial|username|password)\s+)(?:\"[^\"\r\n]*\"|'[^'\r\n]*'|[^\s\[\]<>]+)"
)
MEASUREMENTS: tuple[tuple[str, str | tuple[str, ...], str, bool], ...] = (
    (
        "DspHostTests.RecordDspRenderWallTime(",
        "DxAudio DSP render: ",
        "DSP render timings:",
        False,
    ),
    (
        "DspDistortionTimingTests.RecordDistortionStageCosts",
        "DxAudio Distortion timing: ",
        "Distortion stage timings:",
        False,
    ),
    (
        "DspDistortionTimingTests.RecordDistortionStageCosts",
        "DxAudio Distortion samples: ",
        "",
        True,
    ),
    (
        "AllocationTests.ReplacingAnOverrideAndItsBusReusesEveryMusicVoice",
        "Music timing for ",
        "Music timings",
        False,
    ),
    (
        "AllocationTests.LiveControlWritesAndReadsReuseTheBoundSlot",
        "Live control on ",
        "Live control timings",
        False,
    ),
    (
        "AllocationTests.UpdatingALiveVoiceReusesTheHighRateRing",
        "Live voice on ",
        "Live voice timings",
        False,
    ),
    (
        "AllocationTests.UpdatingAHeldLoopReusesTheVoiceWithoutAllocating",
        "Held loop timing for ",
        "Held loop timings",
        False,
    ),
    (
        "AllocationTests.PlayingOnASixteenVoicePoolAndCentredListenerDoesNotAllocate",
        "Sfx play timing for ",
        "Sfx play timings",
        False,
    ),
    (
        "AllocationTests.DspVoicePoolWarmupSavingsAndWarmedPlayAllocateZeroBytes",
        "Dsp voice pool warm-up ",
        "DSP voice pool warm-up",
        False,
    ),
    (
        "MixMonitorNativeAudioTests.MusicSpectrumRespondsToDucksAndSfxMeterFollowsPan",
        ("Held loop output ", "Timed start "),
        "Rendered loop output",
        False,
    ),
    (
        "AudioMixBusTests.AListenerPeakTapUsesLessThanOnePercentOfABlockDeadline(",
        ("Listener meter tap, ", "Added loudness drain per "),
        "Listener meter timings",
        False,
    ),
    (
        "EditorAllocationTests.MixMonitor",
        "Mix Monitor ",
        "Mix Monitor timings",
        False,
    ),
)
ENVIRONMENT_WARNINGS: tuple[tuple[str, str], ...] = (
    (
        "while verifying Licensing Client signature",
        "Licensing client signature validation failed.",
    ),
    (
        "LicensingClient has failed validation",
        "Licensing client was ignored after failing validation.",
    ),
    (
        "failed because channel doesn't exist",
        "Licensing IPC channel was absent at connection attempt.",
    ),
)


class ValidationFailure(Exception):
    """A rejected validation run."""


@dataclass(frozen=True)
class PlayerBuild:
    """One player build: its name, Unity target, file prefix, editor time limit and smoke entry point.

    ``method`` names the ``SmokePlayerBuild`` method that builds a smoke player; the IL2CPP allocation
    player is built by the test framework instead, so it has none.
    """

    kind: str
    target: str
    prefix: str
    seconds: float
    method: str = ""

    @property
    def receipt(self) -> str:
        return f"DxAudio {self.kind} build validation passed."

    @property
    def time_pattern(self) -> re.Pattern[str]:
        return re.compile(rf"DxAudio {re.escape(self.kind)} build took [0-9]+(?:\.[0-9]+)? s\.")

    @property
    def folder(self) -> str:
        return f"{self.prefix}-build"


WEBGL_BUILD = PlayerBuild("WebGL", "WebGL", "webgl", 3600.0, "WebGl")
# The IL2CPP editor gets 900 s from launch to exit, activation retries included; A5's smoke build took 36 s.
IL2CPP_BUILD = PlayerBuild("IL2CPP", "Win64", "il2cpp", 900.0)
IL2CPP_TIME_PATTERN = IL2CPP_BUILD.time_pattern
# The Android ARMv7 IL2CPP smoke build (#191, A15): ARMv7 is the supported 32-bit player target. A cold build
# compiles the IL2CPP C++ with the NDK and packs the APK with Gradle, so it gets more time than the Windows build.
ANDROID_BUILD = PlayerBuild("Android", "Android", "android", 1500.0, "AndroidArmv7")
ANDROID_APK = "DxAudioSmoke.apk"
ANDROID_ABI = "armeabi-v7a"
ANDROID_IL2CPP_LIBRARY = f"lib/{ANDROID_ABI}/libil2cpp.so"
ANDROID_METADATA = "Metadata/global-metadata.dat"
# Only MusicPlayer reaches this runtime type, and the smoke scene holds no MusicPlayer, so its name in the metadata shows
# that IL2CPP converted DxAudio code past the scene's own components. High stripping kept it too (run 49002079846), so
# it does not tell the stripping level.
ANDROID_RUNTIME_MARKER = "MusicDuckStack"
# The IL2CPP allocation lane (#272): the player that AllocationPlayerBuild.cs writes, and the limit on its run.
# EditMode spends about 12 s in the AllocationTests cases the player runs; the 161 s listener peak-tap cases are
# editor-only and stay in EditorAllocationTests (#259).
ALLOCATION_PLAYER = "DxAudioAllocations.exe"
ALLOCATION_RUN_SECONDS = 600.0
# The test sources the allocation player holds, relative to Tests/Editor. None may use the editor assembly;
# staging removes every other test source. Each file holds one type of its own name, and each "Tests" type is a
# fixture that must pass at least one case, so a source that drops out of the build fails the lane.
ALLOCATION_SUITE = (
    "Core/AllocationCounter.cs",
    "Core/StructKeyAllocationTests.cs",
    "Core/MusicDuckStackTests.cs",
    "Core/Dsp/DspWarmCacheTests.cs",
    "Core/Dsp/DspClockPatternLoopTests.cs",
    "Core/Dsp/DspLiveVoiceCoreTests.cs",
    "Core/Dsp/CrossPlatformFixtureCatalog.cs",
    "Core/Dsp/CrossPlatformFixtureReferences.cs",
    "Core/Dsp/CrossPlatformTierTests.cs",
    "Unity/AllocationTests.cs",
    "Unity/MadeObjects.cs",
)
ALLOCATION_FIXTURES = tuple(
    Path(source).stem for source in ALLOCATION_SUITE if Path(source).stem.endswith("Tests")
)
# Cases that must prove the probes are sensitive: a counter reading 0 or a broken Tier 2 evaluator fails the lane.
POSITIVE_CONTROLS = (
    "The counter sees one allocation in a one-call window",
    "The counter sees allocations in a many-call window",
    "TheProfilerSeesASingleTransientAllocation",
    "TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound",
)
TIER_TWO_REPORT_FIXTURE = "CrossPlatformTierTests"
TIER_TWO_REPORT_CASE = "NonBitExactTierTwoFixturesAreReported"
TIER_TWO_REPORT_PREFIX = "CrossPlatformTier2: "
# The player's test assembly keeps its name, which the runtime's InternalsVisibleTo names, and only player references.
ALLOCATION_TEST_REFERENCES = ("UnityEngine.TestRunner", "WallstopStudios.DxAudio")


@dataclass
class ProcessObservation:
    process_id: int | None = None
    origin: str = "launch-failed"
    raw_exit_code: int | None = None
    exit_code: int | None = None
    completion_exit_code: int | None = None
    worker_exit_codes: list[int] | None = None
    started_utc: datetime = field(default_factory=lambda: datetime.now(UTC))
    ended_utc: datetime | None = None

    def as_json(self) -> dict[str, object]:
        return {
            "ProcessId": self.process_id,
            "StartedUtc": _utc_text(self.started_utc),
            "EndedUtc": None if self.ended_utc is None else _utc_text(self.ended_utc),
            "Origin": self.origin,
            "RawExitCode": self.raw_exit_code,
            "ExitCode": self.exit_code,
            "CompletionExitCode": self.completion_exit_code,
            "WorkerExitCodes": self.worker_exit_codes,
        }


def _utc_text(value: datetime) -> str:
    return value.isoformat(timespec="seconds").replace("+00:00", "Z")


def run_name(unity_version: str, label: str) -> str:
    """Return the per-run directory name, rejecting unsafe labels."""
    if not label or not label.strip():
        return unity_version
    if LABEL_PATTERN.fullmatch(label) is None:
        raise ValidationFailure(f"Label must be empty or match ^[A-Za-z0-9-]+$; got '{label}'.")
    return f"{unity_version}-{label}"


def safe_report(text: str) -> str:
    """Redact credentials and control bytes before any text reaches a job log."""
    secrets = [
        value
        for value in (
            os.environ.get("UNITY_SERIAL", ""),
            os.environ.get("UNITY_EMAIL", ""),
            os.environ.get("UNITY_PASSWORD", ""),
        )
        if value
    ]
    result = text
    for secret in sorted(secrets, key=len, reverse=True):
        result = result.replace(secret, "[REDACTED]")
    result = PRIVATE_KEY_PATTERN.sub("[REDACTED]", result)
    result = LICENSE_ID_PATTERN.sub(r"\1[REDACTED]\2", result)
    result = BEARER_PATTERN.sub(r"\1[REDACTED]", result)
    result = ASSIGNMENT_PATTERN.sub(r"\1[REDACTED]", result)
    result = TOKEN_PATTERN.sub("[REDACTED]", result)
    return CONTROL_PATTERN.sub("?", result)


def write_redacted_tail(path: Path, max_lines: int = 40) -> None:
    """Print a redacted tail, sanitizing before choosing the visible lines."""
    # Concurrent workers leave this to the controller, which can also redact activation secrets.
    if os.environ.get("DXAUDIO_CONCURRENT_WORKER") == "1":
        return
    if not path or not path.is_file():
        print("  | (no log file)", flush=True)
        return
    try:
        raw = path.read_text(encoding="utf-8", errors="replace")
    except OSError:
        print("  | (no log file)", flush=True)
        return
    lines = safe_report(raw).splitlines()
    for line in lines[-max_lines:]:
        print(f"  | {line}", flush=True)


def _has_leading_doctype(text: str) -> bool:
    """Return true only when a DTD declaration precedes the root element."""
    prefix = text.lstrip("\ufeff \t\r\n")
    while True:
        if prefix.startswith("<?"):
            end = prefix.find("?>")
            if end >= 0:
                end += 2
        elif prefix.startswith("<!--"):
            end = prefix.find("-->")
            if end >= 0:
                end += 3
        else:
            break
        if end < 0:
            return True
        prefix = prefix[end:].lstrip("\ufeff \t\r\n")
    return prefix.upper().startswith(("<!DOCTYPE", "<!ENTITY"))


def parse_nunit_result_from_text(text: str) -> ET.Element:
    """Parse one NUnit result, refusing a DTD or an external entity."""
    if len(text) - MAX_RESULT_BYTES > 0:
        raise ValidationFailure("Unity result XML exceeds the 64 MiB limit.")
    if _has_leading_doctype(text):
        raise ValidationFailure("Unity result XML uses a DTD; DtdProcessing is prohibited.")
    try:
        return ET.fromstring(text)  # noqa: S314 - trusted editor output; leading DTD and entities are refused above.
    except ET.ParseError as error:
        raise ValidationFailure(f"Unity result XML could not be read: {error}") from error


def parse_nunit_result(path: Path) -> ET.Element:
    """Read an NUnit result file, refusing a DTD or an external entity."""
    try:
        size = path.stat().st_size
    except OSError as error:
        raise ValidationFailure(f"Unity result XML could not be read: {error}") from error
    if size - MAX_RESULT_BYTES > 0:
        raise ValidationFailure("Unity result XML exceeds the 64 MiB limit.")
    return parse_nunit_result_from_text(path.read_text(encoding="utf-8", errors="replace"))


def assert_passing_nunit_result(
    root: ET.Element, tag: str = "test-run", lane: str = "EditMode"
) -> int:
    """Validate that one NUnit result element accounts for every case and passed."""
    if root.tag != tag or root.get("result") != "Passed":
        raise ValidationFailure(f"Unity did not report a passing {lane} run.")
    counts: dict[str, int] = {}
    for name in ("total", "passed", "failed", "inconclusive", "skipped"):
        value = root.get(name, "")
        if COUNT_PATTERN.fullmatch(value) is None:
            raise ValidationFailure(f"Unity {lane} result has an invalid {name} count.")
        counts[name] = int(value)
    cases = root.findall(".//test-case")
    passed_cases = [case for case in cases if case.get("result") == "Passed"]
    skipped_cases = [case for case in cases if case.get("result") == "Skipped"]
    if (
        counts["passed"] == 0
        or counts["failed"] != 0
        or counts["inconclusive"] != 0
        or counts["total"] != counts["passed"] + counts["skipped"]
        or len(cases) != counts["total"]
        or len(passed_cases) != counts["passed"]
        or len(skipped_cases) != counts["skipped"]
    ):
        raise ValidationFailure(
            f"Unity {lane} result does not account for each test in the passing run."
        )
    return counts["passed"]


def _duration(node: ET.Element, label: str) -> float | None:
    value = node.get("duration", "")
    if not value and node.get("result") in ("Skipped", "NotRun"):
        return None
    try:
        seconds = float(value)
    except ValueError as error:
        raise ValidationFailure(
            f"Unity timing report has a missing or invalid duration among its {label}."
        ) from error
    if seconds != seconds or seconds in (float("inf"), float("-inf")) or seconds < 0:
        raise ValidationFailure(
            f"Unity timing report has a missing or invalid duration among its {label}."
        )
    return seconds


def _measurements(root: ET.Element, target: str) -> list[str]:
    lines: list[str] = []
    for test_suffix, prefix, label, log_only in MEASUREMENTS:
        test_prefix = f"WallstopStudios.DxAudio.Tests.Editor.{test_suffix}"
        measurement_lines: list[str] = []
        for case in root.findall(".//test-case"):
            if not case.get("fullname", "").startswith(test_prefix):
                continue
            for output in case.findall("output"):
                text = safe_report("".join(output.itertext()))
                measurement_lines.extend(
                    f"  | {line}" for line in text.splitlines() if line.startswith(prefix)
                )
        if not measurement_lines:
            continue
        if log_only:
            for line in measurement_lines:
                print(line, flush=True)
        else:
            lines.append(f"{target} {label}")
            lines.extend(measurement_lines)
    return lines


def write_nunit_timings(root: ET.Element, run_label: str = "") -> None:
    """Print the slowest fixtures and cases, scoped measurements, and a summary."""
    if root.tag != "test-run":
        raise ValidationFailure("Unity timing report requires an NUnit test-run.")
    lines: list[str] = []
    warnings: list[str] = []
    groups: tuple[tuple[str, str, float], ...] = (
        ("fixtures", './/test-suite[@type="TestFixture"]', 120.0),
        ("test cases", ".//test-case", 0.0),
    )
    for label, xpath, budget in groups:
        timings: list[tuple[str, float]] = []
        for node in root.findall(xpath):
            seconds = _duration(node, label)
            if seconds is None:
                continue
            name = node.get("fullname") or node.get("name") or ""
            timings.append((name, seconds))
            if 0 < budget < seconds:
                safe_name = WHITESPACE_PATTERN.sub(" ", safe_report(name))
                warnings.append(
                    f"Fixture {safe_name} took {seconds:.3f}s, over the {budget:.0f}s budget."
                )
        timings.sort(key=lambda item: (-item[1], item[0]))
        lines.append(f"Unity EditMode slowest {label}:")
        for name, seconds in timings[:30]:
            safe_name = WHITESPACE_PATTERN.sub(" ", safe_report(name))
            lines.append(f"  | {seconds:.3f}s  {safe_name}")

    lines.extend(_measurements(root, "Unity EditMode"))
    for line in lines:
        print(line, flush=True)
    for warning in warnings:
        print(f"::warning::{warning.replace('%', '%25')}", flush=True)
    summary_path = os.environ.get("GITHUB_STEP_SUMMARY", "")
    if summary_path:
        safe_html = html.escape("\n".join(lines))
        suffix = f" ({html.escape(safe_report(run_label))})" if run_label else ""
        with Path(summary_path).open("a", encoding="utf-8", newline="") as summary:
            summary.write(f"\n### Unity EditMode timings{suffix}\n\n<pre>{safe_html}</pre>\n")


def write_environment_warnings(path: Path) -> None:
    """Report known licensing-client noise without failing a green run."""
    if not path.is_file():
        print("Unity environment warnings: nothing was scanned.", flush=True)
        return
    lines = path.read_text(encoding="utf-8", errors="replace").splitlines()
    matches = 0
    for pattern, message in ENVIRONMENT_WARNINGS:
        count = sum(1 for line in lines if pattern in line)
        if count == 0:
            continue
        matches += count
        print(
            f"::warning::{message} Observed {count} time(s). "
            "License cleanup is checked separately.",
            flush=True,
        )
    print(
        f"Unity environment warnings: scanned {len(lines)} log line(s), {matches} match(es).",
        flush=True,
    )


def read_log_delta(path: Path, offset: int) -> tuple[str, int]:
    """Read only new bytes, sharing Unity's open log until the editor exits."""
    if not path.exists():
        return "", offset
    try:
        with path.open("rb") as stream:
            length = stream.seek(0, os.SEEK_END)
            if length < offset:
                offset = 0
            stream.seek(offset, os.SEEK_SET)
            data = stream.read()
            return data.decode("utf-8", errors="replace"), stream.tell()
    except OSError:
        return "", offset


def is_transient_activation(log_path: Path, results_path: Path) -> bool:
    """Return true only for the seat handoff Unity can recover from."""
    if results_path.exists() or not log_path.exists():
        return False
    log = log_path.read_text(encoding="utf-8", errors="replace")
    if STARTUP_PATTERN.search(log) is not None:
        return False
    if ACTIVATION_PERMANENT_PATTERN.search(log) is not None:
        return False
    return ACTIVATION_TRANSIENT_PATTERN.search(log) is not None


def _kill_tree(process: subprocess.Popen[bytes]) -> None:
    if sys.platform == "win32":
        with contextlib.suppress(subprocess.TimeoutExpired):
            subprocess.run(  # noqa: S603 - fixed system command with numeric process ID.
                ["taskkill", "/PID", str(process.pid), "/T", "/F"],  # noqa: S607 - Windows utility.
                stdout=subprocess.DEVNULL,
                stderr=subprocess.DEVNULL,
                check=False,
                timeout=STOP_SECONDS,
            )
    else:
        with contextlib.suppress(ProcessLookupError):
            os.killpg(os.getpgid(process.pid), signal.SIGKILL)


def credential_args() -> list[str]:
    """Unity's activation arguments. Pass them only in an argument list, and never print them."""
    return [
        "-serial",
        os.environ["UNITY_SERIAL"],
        "-username",
        os.environ["UNITY_EMAIL"],
        "-password",
        os.environ["UNITY_PASSWORD"],
    ]


def editor_command(editor_path: Path, unity_args: Sequence[str]) -> list[str]:
    """The command that starts the editor: a test double is a Python or PowerShell script."""
    if editor_path.suffix.lower() == ".py":
        return [sys.executable, str(editor_path), *unity_args]
    if editor_path.suffix.lower() == ".ps1":
        return [
            "pwsh",
            "-NoProfile",
            "-NonInteractive",
            "-File",
            str(editor_path),
            *unity_args,
        ]
    return [str(editor_path), *unity_args]


def invoke_unity(
    command: Sequence[str],
    environment: dict[str, str],
    log_path: Path,
    observation_path: Path,
    timeout_seconds: float,
    stall_seconds: int,
    completion_grace_seconds: int,
    watch_test_completion: bool,
) -> ProcessObservation:
    """Run Unity with a wall, stall, and completion watchdog."""
    observation = ProcessObservation()
    process: subprocess.Popen[bytes] | None = None
    workers: editor_workers.EditorWorkers | None = None
    started = time.monotonic()
    try:
        creation_flags = 0
        if sys.platform == "win32":
            creation_flags = getattr(subprocess, "CREATE_NEW_PROCESS_GROUP", 0)
        process = subprocess.Popen(  # noqa: S603 - command is assembled from validated inputs.
            list(command),
            env=environment,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            creationflags=creation_flags,
            start_new_session=sys.platform != "win32",
        )
        observation.process_id = process.pid
        observation.origin = "process-exit"
        if sys.platform == "win32" and EDIT_MODE_RUN in command:
            workers = editor_workers.EditorWorkers(ctypes.WinDLL("kernel32"), process.pid)
        last_output = 0.0
        completed_time = 0.0
        offset = 0
        observed_length = 0
        partial_line = ""
        while process.poll() is None:
            if workers is not None:
                workers.sample()
            elapsed = time.monotonic() - started
            if watch_test_completion and observation.completion_exit_code is None:
                try:
                    length = log_path.stat().st_size
                except OSError:
                    length = observed_length
                if length != observed_length:
                    observed_length = length
                    last_output = elapsed
                delta, offset = read_log_delta(log_path, offset)
                if delta:
                    last_output = elapsed
                    buffer = partial_line + delta
                    end = buffer.rfind("\n")
                    if end >= 0:
                        complete = buffer[: end + 1]
                        partial_line = buffer[end + 1 :]
                        for line in complete.splitlines():
                            match = COMPLETION_PATTERN.fullmatch(line.rstrip("\r"))
                            if match is not None:
                                observation.completion_exit_code = int(match.group("code"))
                                completed_time = elapsed
                                break
                    else:
                        partial_line = buffer
            origin: str | None = None
            if timeout_seconds <= elapsed:
                origin = "wall-timeout"
            elif observation.completion_exit_code is not None and completion_grace_seconds <= (
                elapsed - completed_time
            ):
                origin = "completion-grace"
            elif (
                watch_test_completion
                and observation.completion_exit_code is None
                and 0 < stall_seconds <= (elapsed - last_output)
            ):
                origin = "stall-timeout"
            if origin is None:
                time.sleep(0.25)
                continue
            if process.poll() is not None:
                break
            _kill_tree(process)
            observation.origin = origin
            try:
                process.wait(timeout=5)
            except subprocess.TimeoutExpired as error:
                raise ValidationFailure(
                    "Unity did not stop after the watchdog terminated its process tree."
                ) from error
            break
        observation.raw_exit_code = process.wait()
        if observation.origin == "wall-timeout":
            observation.exit_code = 124
        elif observation.origin == "stall-timeout":
            observation.exit_code = 125
        elif observation.origin == "completion-grace":
            observation.exit_code = observation.completion_exit_code
        else:
            observation.exit_code = observation.raw_exit_code
            if workers is not None and observation.exit_code == 0:
                observation.worker_exit_codes = workers.results()
        return observation
    finally:
        if workers is not None:
            workers.close()
        if process is not None:
            try:
                if process.poll() is None:
                    _kill_tree(process)
                    process.wait(timeout=5)
            except (OSError, subprocess.TimeoutExpired):
                pass
        observation.ended_utc = datetime.now(UTC)
        observation_path.parent.mkdir(parents=True, exist_ok=True)
        observation_path.write_text(
            json.dumps(observation.as_json(), indent=2) + "\n", encoding="utf-8"
        )


def check_worker_exits(
    log_text: str, project: Path, observation: ProcessObservation, label: str
) -> None:
    markers = (
        "EditMode ready",
        "EditMode startup failed",
        "EditMode cleanup failed",
        "Test run completed",
    )
    messages = [line for line in log_text.splitlines() if line.startswith(markers)]
    count = len(list((project / "Logs").glob("AssetImportWorker*.log")))
    codes = observation.worker_exit_codes
    print(f"EditMode import worker logs: {count}.", flush=True)
    if (
        observation.origin != "process-exit"
        or observation.completion_exit_code not in (None, 0)
        or len(messages) != 2
        or not (start := WORKER_READY.fullmatch(messages[0]))
        or not (finish := WORKER_RECEIPT.fullmatch(messages[1]))
    ):
        raise ValidationFailure(f"Unity did not confirm import worker shutdown on {label}.")
    if codes is not None:
        print(f"EditMode worker exits before editor exit: {codes}.", flush=True)
        if len(codes) < max(count, int(start[1]), int(finish[1])) or any(codes):
            raise ValidationFailure(f"Missing or failed import worker shutdown on {label}.")
    elif sys.platform == "win32":
        raise ValidationFailure(f"Missing import worker shutdown evidence on {label}.")
    print(f"Unity confirmed import worker shutdown on {label}.", flush=True)


def invoke_with_retry(
    command: Sequence[str],
    environment: dict[str, str],
    log_path: Path,
    results_path: Path,
    timeout_seconds: float,
    retry_budget_seconds: float,
    stall_seconds: int,
    completion_grace_seconds: int,
    watch_test_completion: bool,
) -> ProcessObservation:
    """Run Unity, and run it again while it stops at a seat that the last holder has not yet given back."""
    launch_started = time.monotonic()
    retry_window = min(retry_budget_seconds, timeout_seconds)
    observation_path = log_path.parent / "process-observation.json"
    attempt = 0
    while True:
        attempt += 1
        remaining = timeout_seconds - (time.monotonic() - launch_started)
        observation = invoke_unity(
            command,
            environment,
            log_path,
            observation_path,
            remaining,
            stall_seconds,
            completion_grace_seconds,
            watch_test_completion,
        )
        if (
            observation.origin != "process-exit"
            or observation.exit_code == 0
            or retry_window <= (time.monotonic() - launch_started)
            or not is_transient_activation(log_path, results_path)
        ):
            return observation
        remaining = retry_window - (time.monotonic() - launch_started)
        delay = min(60.0, 5.0 * (2.0 ** (attempt - 1)), remaining / 2.0)
        if delay <= 0:
            return observation
        print(
            "::warning::Unity activation hit its 20111 seat limit before project startup. "
            "Retrying within the activation budget.",
            flush=True,
        )
        time.sleep(delay)
        if retry_window <= (time.monotonic() - launch_started):
            return observation
        log_path.unlink(missing_ok=True)


def _write_json(path: Path, value: dict[str, object]) -> None:
    path.write_text(json.dumps(value, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")


def _manifest_dependencies(dxmessaging_version: str) -> dict[str, object]:
    manifest: dict[str, object] = {
        "dependencies": {
            "com.unity.modules.audio": "1.0.0",
            "com.unity.modules.imgui": "1.0.0",
        }
    }
    if dxmessaging_version:
        manifest["scopedRegistries"] = [
            {
                "name": "npmjs",
                "url": "https://registry.npmjs.org",
                "scopes": ["com.wallstop-studios"],
            }
        ]
    return manifest


def _stage_unity_helpers(project_path: Path, staged_package: Path) -> dict[str, str]:
    inventory = TOOLING_ROOT / ".github/checks/unity-helpers-inventory.json"
    revision = json.loads(inventory.read_text(encoding="utf-8"))["revision"]
    helper_path = project_path / "UnityHelpers"
    helper_path.mkdir()
    commands = (
        ("init", "--quiet"),
        (
            "fetch",
            "--quiet",
            "--depth=1",
            "https://github.com/Ambiguous-Interactive/unity-helpers.git",
            revision,
        ),
        ("-c", "core.longpaths=true", "checkout", "--quiet", "--detach", "FETCH_HEAD"),
    )
    for arguments in commands:
        subprocess.run(("git", *arguments), cwd=helper_path, check=True, timeout=180)  # noqa: S603, S607 - fixed Git operations and inventory pin.

    # Keep a single copy of the diagnostic analyzer in assemblies that reference both packages.
    analyzer = helper_path / "Runtime/Analyzers/WallstopStudios.UnityHelpers.Analyzers.dll"
    pinned = staged_package / "Runtime" / analyzer.name
    if analyzer.read_bytes() != pinned.read_bytes():
        raise ValidationFailure(
            "The staged Unity Helpers analyzer does not match the DxAudio analyzer."
        )
    analyzer.unlink()
    analyzer.with_name(analyzer.name + ".meta").unlink()

    upstream_manifest = helper_path / ".github/unity-test-project-modules.json"
    modules = cast(
        "dict[str, str]",
        json.loads(upstream_manifest.read_text(encoding="utf-8"))["modules"],
    )
    return {**modules, "com.wallstop-studios.unity-helpers": "file:../UnityHelpers"}


def _check_receipt(
    log_path: Path,
    receipt: str,
    import_smoke: bool,
    receipt_kind: str = "player script",
) -> None:
    lines = log_path.read_text(encoding="utf-8", errors="replace").splitlines()
    if any(line == receipt for line in lines):
        return
    write_redacted_tail(log_path)
    if import_smoke:
        raise ValidationFailure(
            f"Unity did not emit the expected import validation receipt: {receipt}"
        )
    raise ValidationFailure(
        f"Unity did not emit the expected {receipt_kind} validation receipt: {receipt}"
    )


def _validate_webgl_build(build_path: Path) -> None:
    """Verify one WebGL build output and print its artifact inventory."""
    index_path = build_path / "index.html"
    if not index_path.is_file():
        raise ValidationFailure(
            f"Unity did not produce an index.html for the WebGL build: {build_path}"
        )
    wasm_files = sorted(build_path.rglob("*.wasm"))
    data_files = sorted(build_path.rglob("*.data"))
    if not wasm_files:
        raise ValidationFailure("The WebGL build is missing its wasm artifact.")
    if not data_files:
        raise ValidationFailure("The WebGL build is missing its data artifact.")
    total_bytes = 0
    file_count = 0
    for path in sorted(build_path.rglob("*")):
        if path.is_file():
            file_count += 1
            total_bytes += path.stat().st_size
    print(
        f"WebGL build inventory: {file_count} file(s), {total_bytes} byte(s).",
        flush=True,
    )
    for path in (index_path, wasm_files[0], data_files[0]):
        print(f"  | {path.name}: {path.stat().st_size} byte(s)", flush=True)


def check_integration_results(root: ET.Element, integration: str, enabled: bool) -> None:
    name = f"WallstopStudios.DxAudio.Tests.Integration.{integration}"
    suites = [
        suite
        for suite in root.findall(".//test-suite")
        if suite.get("type") == "Assembly" and suite.get("name") in (name, name + ".dll")
    ]
    error = f"The EditMode results do not match the expected {integration} test state."
    if len(suites) != int(enabled):
        raise ValidationFailure(error)
    if enabled:
        suite = suites[0]
        reported = suite.get("passed", "")
        actual = sum(1 for case in suite.findall(".//test-case") if case.get("result") == "Passed")
        if COUNT_PATTERN.fullmatch(reported) is None or actual <= 0 or int(reported) != actual:
            raise ValidationFailure(f"{error} The suite must account for its passing test cases.")


# Balance integration-independent tests by fixture time on the slower runner (#259).
# Exclude only the other project's category. Every untagged case still runs in both.
PAIRED_PROBES = {
    "no-integration": (
        "!DxAudioAllocationIntegration",
        {
            "PlayingACueWithAChainDoesNotAllocate": 9,
            "RenderingANoiseGateThroughOpenAndCloseDoesNotAllocate": 1,
        },
    ),
    "integration": (
        "!DxAudioAllocationBase",
        {
            "PlayingACueWithAGraphDoesNotAllocate": 7,
            "PlayingACueOnAFullPoolDoesNotAllocate": 2,
            "RenderingAMixBusBlockDoesNotAllocate": 1,
            "AListenerPeakTapDoesNotAllocate": 4,
            "AListenerPeakTapUsesLessThanOnePercentOfABlockDeadline": 4,
            "ImpactSourcesAndSourceGraphDoNotAllocatePerBlock": 1,
            "PlayingWithTheMixMonitorEnabledDoesNotAllocate": 1,
            "GraphAuditionMetersAndSpectrumDoNotAllocateAtFullCapacity": 1,
        },
    ),
}


def check_paired_probes(root: ET.Element, label: str) -> None:
    """Require distinct passing cases for the assigned methods and none from the other group."""
    for owner, (_, counts) in PAIRED_PROBES.items():
        for method, count in counts.items():
            expected = count if owner == label else 0
            cases = root.findall(f".//test-case[@methodname='{method}']")
            passed = {
                case.get("fullname")
                for case in cases
                if case.get("result") == "Passed" and case.get("fullname")
            }
            if len(cases) != expected or len(passed) != expected:
                raise ValidationFailure(
                    f"{label} needs {expected} distinct passing {method} cases. "
                    f"Found {len(passed)} passed among {len(cases)} results."
                )
    total = sum(PAIRED_PROBES[label][1].values())
    print(f"{label} passed {total} assigned allocation and mix bus cases.", flush=True)


def _documentation_inputs(docs: Path, *, with_integration: bool) -> dict[str, str]:
    definitions = doc_examples.definitions(with_integration=with_integration)
    paths = {path.relative_to(docs).as_posix() for path in docs.rglob("*.asmdef")}
    if paths != definitions.keys():
        raise ValidationFailure("Unexpected documentation assembly definitions.")
    for relative, expected in definitions.items():
        path = docs / relative
        if json.loads(path.read_text(encoding="utf-8")) != expected:
            raise ValidationFailure(f"Unexpected documentation assembly settings in {relative}.")
        if not any(path.parent.glob("DocSnippet[0-9]*.cs")):
            raise ValidationFailure(f"No documentation examples for {relative}.")
    if (docs / "DocSnippetDialogueMessages.cs").is_file() != with_integration:
        raise ValidationFailure("Documentation examples disagree with the DxMessaging setting.")
    paths.update(path.relative_to(docs).as_posix() for path in docs.rglob("DocSnippet*.cs"))
    return _fingerprints(docs, sorted(paths))


def _check_documentation(project: Path, inputs: dict[str, str], *, with_integration: bool) -> None:
    docs = project / "Assets/DocSnippets"
    if _documentation_inputs(docs, with_integration=with_integration) != inputs:
        raise ValidationFailure("Documentation examples changed during Unity compilation.")
    assemblies = project / "Library/ScriptAssemblies"
    for relative, definition in doc_examples.definitions(with_integration=with_integration).items():
        name = definition["name"]
        binary = assemblies / f"{name}.dll"
        if not binary.is_file() or binary.stat().st_size == 0:
            raise ValidationFailure(f"Unity did not compile the documentation examples in {name}.")
        count = len(list((docs / relative).parent.glob("DocSnippet[0-9]*.cs")))
        print(f"Compiled {count} documentation examples in {name}.", flush=True)
    print("Unity compiled the documentation examples.", flush=True)


def _validate_results(
    results_path: Path,
    dxmessaging_version: str,
    with_unity_helpers: bool,
    docs_inputs: dict[str, str],
    project_path: Path,
    run_label: str,
    paired_label: str,
    in_process: bool,
) -> None:
    root = parse_nunit_result(results_path)
    passed = assert_passing_nunit_result(root)
    if paired_label:
        check_paired_probes(root, paired_label)
    scope = "WallstopStudios.DxAudio.Tests.Editor."
    controls = [
        "AnalyzerActivation.AllExpectedAssembliesUseThePinnedAnalyzers",
        "AnalyzerActivation.AssemblyDefinitionsMatchTheCompilerReferenceGraph",
        "AnalyzerActivation.EditorOnlyAssembliesContainNoConcreteMonoBehaviours",
    ]
    if in_process:
        controls.extend(
            (
                "AnalyzerActivation.AssetRefreshStaysInProcessOnTheEditorAffectedByTheShutdownCrash",
                "MixMonitorNativeAudioTests.TransportLoopsCapturedFramesAndCopiesTheirDataInPlayMode",
            )
        )
        # The stereo probe enters Play Mode but can skip when offline rendering is unavailable.
        spectrum = "MixMonitorNativeAudioTests.MusicSpectrumRespondsToDucksAndSfxMeterFollowsPan"
        if len(root.findall(f".//test-case[@fullname='{scope}{spectrum}']")) != 1:
            raise ValidationFailure(f"Unity did not report exactly one {spectrum} result.")
    for test in controls:
        evidence = root.findall(f".//test-case[@fullname='{scope}{test}']")
        if len(evidence) != 1 or evidence[0].get("result") != "Passed":
            raise ValidationFailure(f"Unity did not report a passing {test} control.")
    if in_process:
        print(f"Unity confirmed in-process asset refresh on {run_label}.", flush=True)
    check_integration_results(root, "DxMessaging", bool(dxmessaging_version))
    check_integration_results(root, "UnityHelpers", with_unity_helpers)
    _check_documentation(project_path, docs_inputs, with_integration=bool(dxmessaging_version))
    print(f"EditMode passed {passed} tests on {run_label}.", flush=True)
    write_nunit_timings(root, run_label)


def _run_smoke(
    options: argparse.Namespace,
    package_root: Path,
    assets_path: Path,
    packages_path: Path,
    manifest: dict[str, object],
) -> tuple[list[str], str, float]:
    """Stage an archive or import smoke and return its Unity arguments."""
    player_smoke = options.archive_smoke or options.integration_player_smoke
    import_archive = options.unity_import_archive or ""
    if import_archive:
        if player_smoke or not Path(import_archive).is_file():
            raise ValidationFailure("Unity import validation requires its own archive and project.")
        editor_path = assets_path / "Editor"
        editor_path.mkdir(parents=True, exist_ok=True)
        source = package_root / ".net-tests/UnityValidation/UnityPackageSmoke.cs"
        (editor_path / source.name).write_bytes(source.read_bytes())
        return (
            [
                "-executeMethod",
                "WallstopStudios.DxAudio.Validation.UnityPackageSmoke.Run",
            ],
            "DxAudio Unity import validation passed.",
            float(min(options.editor_timeout_seconds, 300)),
        )
    consumer_archive = options.consumer_archive or ""
    if player_smoke:
        if not consumer_archive or not Path(consumer_archive).is_file():
            raise ValidationFailure("The pristine consumer tarball is missing.")
        if options.archive_smoke and (
            options.integration_player_smoke or options.dxmessaging_version
        ):
            raise ValidationFailure(
                "The consumer archive smoke requires the optional integration to be absent."
            )
        if options.integration_player_smoke and not options.dxmessaging_version:
            raise ValidationFailure("The integration player smoke requires a DxMessaging version.")
        (packages_path / "dxaudio.tgz").write_bytes(Path(consumer_archive).read_bytes())
        dependencies = manifest["dependencies"]
        if not isinstance(dependencies, dict):
            raise ValidationFailure("The package manifest has no dependency table.")
        dependencies["com.wallstop-studios.dxaudio"] = "file:dxaudio.tgz"
        editor_path = assets_path / "Editor"
        editor_path.mkdir(parents=True, exist_ok=True)
        doc_examples.stage(
            package_root,
            assets_path / "DocSnippets",
            with_integration=bool(options.dxmessaging_version),
        )
        source = package_root / ".net-tests/UnityValidation/ArchiveSmoke.cs"
        (editor_path / source.name).write_bytes(source.read_bytes())
        if options.integration_player_smoke:
            method = "WallstopStudios.DxAudio.Validation.ArchiveSmoke.RunWithIntegration"
            receipt = "DxAudio integration player script validation passed."
        else:
            method = "WallstopStudios.DxAudio.Validation.ArchiveSmoke.Run"
            receipt = "DxAudio archive and player script validation passed."
        return (
            ["-quit", "-executeMethod", method],
            receipt,
            float(min(options.editor_timeout_seconds, 420)),
        )
    return [], "", 0.0


def _stage_package(package_root: Path, project_path: Path, manifest: dict[str, object]) -> None:
    """Stage the package beside the project and point the manifest at it."""
    prepare_script = TOOLING_ROOT / "scripts/unity/prepare-package.py"
    prepare_args = [
        sys.executable,
        str(prepare_script),
        "--source",
        str(package_root),
        "--destination",
        str(project_path / "DxAudio"),
    ]
    staged = subprocess.run(  # noqa: S603 - fixed interpreter and repository script.
        prepare_args,
        cwd=package_root,
        capture_output=True,
        text=True,
        errors="replace",
        check=False,
    )
    if staged.returncode != 0:
        raise ValidationFailure(
            "Could not stage the analysis package (exit code "
            f"{staged.returncode}).\n{staged.stdout}\n{staged.stderr}"
        )
    dependencies = manifest["dependencies"]
    if not isinstance(dependencies, dict):
        raise ValidationFailure("The package manifest has no dependency table.")
    dependencies["com.wallstop-studios.dxaudio"] = "file:../DxAudio"


def _copy_sources(package_root: Path, sources: Sequence[tuple[str, Path]], kind: str) -> None:
    """Copy validation sources from .net-tests/UnityValidation into the disposable project."""
    for name, destination in sources:
        source = package_root / ".net-tests/UnityValidation" / name
        if not source.is_file():
            raise ValidationFailure(f"The {kind} script is missing: {name}")
        destination.mkdir(parents=True, exist_ok=True)
        (destination / name).write_bytes(source.read_bytes())


def _stage_player_build(
    build: PlayerBuild,
    package_root: Path,
    project_path: Path,
    assets_path: Path,
    manifest: dict[str, object],
) -> list[str]:
    """Stage the package and the smoke scripts, and return the build's Unity arguments."""
    _stage_package(package_root, project_path, manifest)
    editor = assets_path / "Editor"
    _copy_sources(
        package_root,
        (
            ("SmokePlayerBuild.cs", editor),
            ("PlayerBuildErrors.cs", editor),
            ("WebGlSmokePlayer.cs", assets_path),
        ),
        f"{build.kind} smoke",
    )
    if build == WEBGL_BUILD:
        shutil.copytree(package_root / "Samples~/Synthesis", assets_path / "Samples/Synthesis")
    return [
        "-buildTarget",
        build.target,
        "-quit",
        "-executeMethod",
        f"WallstopStudios.DxAudio.Validation.SmokePlayerBuild.{build.method}",
    ]


def _assembly_definition(
    name: str, references: Sequence[str], platforms: Sequence[str]
) -> dict[str, object]:
    """A test-only assembly definition that compiles against NUnit."""
    return {
        "name": name,
        "references": list(references),
        "includePlatforms": list(platforms),
        "excludePlatforms": [],
        "allowUnsafeCode": False,
        "overrideReferences": True,
        "precompiledReferences": ["nunit.framework.dll"],
        "autoReferenced": False,
        "defineConstraints": ["UNITY_INCLUDE_TESTS"],
        "versionDefines": [],
        "noEngineReferences": False,
    }


def _stage_allocation_player(
    package_root: Path,
    project_path: Path,
    assets_path: Path,
    artifacts_path: Path,
    manifest: dict[str, object],
) -> list[str]:
    """Stage the allocation suite as a player test assembly, and return the editor's arguments."""
    _stage_package(package_root, project_path, manifest)
    tests = project_path / "DxAudio/Tests/Editor"
    for source in sorted(tests.rglob("*.cs")):
        if source.relative_to(tests).as_posix() not in ALLOCATION_SUITE:
            source.unlink()
            source.with_name(source.name + ".meta").unlink(missing_ok=True)
    missing = [name for name in ALLOCATION_SUITE if not (tests / name).is_file()]
    if missing:
        raise ValidationFailure(f"The allocation suite is missing: {', '.join(missing)}")
    definition_path = tests / "WallstopStudios.DxAudio.Tests.Editor.asmdef"
    definition = cast(
        "dict[str, object]", json.loads(definition_path.read_text(encoding="utf-8-sig"))
    )
    # A player holds only assemblies for every platform, and no player has an editor assembly.
    definition["includePlatforms"] = []
    definition["references"] = list(ALLOCATION_TEST_REFERENCES)
    _write_json(definition_path, definition)
    rig = assets_path / "DxAudioAllocations"
    _copy_sources(
        package_root,
        (
            ("AllocationPlayerBuild.cs", rig / "Editor"),
            ("PlayerBuildErrors.cs", rig / "Editor"),
            ("AllocationPlayerResults.cs", rig / "Player"),
        ),
        "IL2CPP allocation",
    )
    rig_name = "WallstopStudios.DxAudio.Validation.Allocations"
    _write_json(
        rig / "Editor" / f"{rig_name}.Editor.asmdef",
        _assembly_definition(
            f"{rig_name}.Editor",
            ("UnityEngine.TestRunner", "UnityEditor.TestRunner"),
            ("Editor",),
        ),
    )
    _write_json(
        rig / "Player" / f"{rig_name}.asmdef",
        _assembly_definition(rig_name, ("UnityEngine.TestRunner",), ()),
    )
    # Code stripping must keep the result callback, which only an assembly attribute names, and the tests.
    (rig / "link.xml").write_text(
        "<linker>\n"
        f'  <assembly fullname="{rig_name}" preserve="all" />\n'
        '  <assembly fullname="WallstopStudios.DxAudio.Tests.Editor" preserve="all" />\n'
        "</linker>\n",
        encoding="utf-8",
    )
    dependencies = cast("dict[str, str]", manifest["dependencies"])
    dependencies["com.unity.test-framework"] = "1.4.6"
    manifest["testables"] = ["com.wallstop-studios.dxaudio"]
    settings = artifacts_path / "il2cpp-test-settings.json"
    _write_json(settings, {"scriptingBackend": "IL2CPP"})
    return [
        "-buildTarget",
        IL2CPP_BUILD.target,
        "-runTests",
        "-testPlatform",
        "StandaloneWindows64",
        "-testSettingsFile",
        str(settings),
    ]


def _print_build_errors(log_path: Path, build: PlayerBuild) -> None:
    """Print every error the smoke builder recorded, which a long log can push out of its tail."""
    if not log_path.is_file():
        return
    prefix = f"DxAudio {build.kind} build error: "
    text = safe_report(log_path.read_text(encoding="utf-8", errors="replace"))
    for line in text.splitlines():
        if line.startswith(prefix):
            print(line, flush=True)


def _validate_il2cpp_build(build_path: Path, log_path: Path, editor_seconds: float) -> None:
    """Verify that IL2CPP built the Windows player, and print its build time and inventory."""
    if not (build_path / "GameAssembly.dll").is_file():
        raise ValidationFailure(
            f"The IL2CPP build has no GameAssembly.dll, so Unity did not build it with IL2CPP: {build_path}"
        )
    for line in log_path.read_text(encoding="utf-8", errors="replace").splitlines():
        if IL2CPP_TIME_PATTERN.fullmatch(line) is not None:
            print(line, flush=True)
    print(f"IL2CPP build editor time: {editor_seconds:.0f} s.", flush=True)
    files = [path for path in build_path.rglob("*") if path.is_file()]
    total_bytes = sum(path.stat().st_size for path in files)
    print(
        f"IL2CPP build inventory: {len(files)} file(s), {total_bytes} byte(s).",
        flush=True,
    )


def _validate_android_build(build_path: Path, log_path: Path, editor_seconds: float) -> None:
    """Verify that IL2CPP built the whole runtime into the APK for armeabi-v7a alone, and print its time and size."""
    apk = build_path / ANDROID_APK
    if not apk.is_file():
        raise ValidationFailure(f"The Android build wrote no {ANDROID_APK}: {build_path}")
    try:
        with zipfile.ZipFile(apk) as archive:
            sizes = {entry.filename: entry.file_size for entry in archive.infolist()}
            metadata = [name for name in sizes if name.endswith("/" + ANDROID_METADATA)]
            converted = archive.read(metadata[0]) if len(metadata) == 1 else b""
    except zipfile.BadZipFile as error:
        raise ValidationFailure(
            f"The Android build's {ANDROID_APK} is not an archive: {error}"
        ) from error
    native = sorted(name for name in sizes if name.startswith("lib/") and not name.endswith("/"))
    abis = sorted({name.split("/")[1] for name in native if name.count("/") == 2})
    if abis != [ANDROID_ABI]:
        raise ValidationFailure(
            f"The Android build holds native code for {', '.join(abis) or 'no ABI'}, "
            f"not {ANDROID_ABI} alone."
        )
    if ANDROID_IL2CPP_LIBRARY not in sizes:
        raise ValidationFailure(
            f"The Android build has no {ANDROID_IL2CPP_LIBRARY}, so Unity did not build it with "
            f"IL2CPP. Native files: {', '.join(native)}"
        )
    if len(metadata) != 1:
        raise ValidationFailure(
            f"The Android build holds {len(metadata)} {ANDROID_METADATA} file(s), not one."
        )
    if ANDROID_RUNTIME_MARKER.encode("ascii") not in converted:
        raise ValidationFailure(
            f"The Android build's IL2CPP metadata has no {ANDROID_RUNTIME_MARKER}, so IL2CPP did not "
            "convert the whole DxAudio runtime."
        )
    times = [
        line
        for line in log_path.read_text(encoding="utf-8", errors="replace").splitlines()
        if ANDROID_BUILD.time_pattern.fullmatch(line) is not None
    ]
    if not times:
        raise ValidationFailure("The Android build did not log its build time.")
    print(times[-1], flush=True)
    print(f"Android build editor time: {editor_seconds:.0f} s.", flush=True)
    print(
        f"Android build: {ANDROID_APK} {apk.stat().st_size} byte(s); "
        f"{ANDROID_IL2CPP_LIBRARY} {sizes[ANDROID_IL2CPP_LIBRARY]} byte(s); "
        f"{metadata[0]} {len(converted)} byte(s), with {ANDROID_RUNTIME_MARKER}.",
        flush=True,
    )


def write_failed_cases(root: ET.Element) -> int:
    """Print each failed NUnit case with its message on one redacted line, and return the count."""
    failed = 0
    for case in root.iter("test-case"):
        if case.get("result") not in ("Failed", "Error"):
            continue
        failed += 1
        message = ""
        failure = case.find("failure/message")
        if failure is not None:
            message = WHITESPACE_PATTERN.sub(" ", safe_report("".join(failure.itertext()))).strip()
        name = WHITESPACE_PATTERN.sub(" ", safe_report(case.get("fullname", ""))).strip()
        print(f"  | {name}: {message}", flush=True)
    return failed


def _extract_tier_two_report(root: ET.Element) -> list[str]:
    """Return the CrossPlatformTier2 non-bit-exact report from CrossPlatformTierTests."""
    for suite in root.iter("test-suite"):
        if suite.get("type") != "TestFixture" or suite.get("name") != TIER_TWO_REPORT_FIXTURE:
            continue
        for case in suite.iter("test-case"):
            if case.get("name") != TIER_TWO_REPORT_CASE:
                continue
            lines: list[str] = []
            for output in case.findall("output"):
                text = safe_report("".join(output.itertext()))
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
                return lines
    return []


def check_allocation_result(root: ET.Element) -> int:
    """Require a passing IL2CPP player suite in which every fixture, control, and Tier 2 report ran."""
    tier_two_report = _extract_tier_two_report(root)
    if root.tag == "test-suite" and root.get("result") != "Passed":
        print("IL2CPP allocation failures:", flush=True)
        failed = write_failed_cases(root)
        for line in tier_two_report:
            print(line, flush=True)
        # An ignored case or a fixture setup error fails the root without a failed case.
        reason = root.find("failure/message")
        parts = (
            root.get("result", "no result"),
            root.get("label", ""),
            root.get("site", ""),
            "" if reason is None else "".join(reason.itertext()),
        )
        detail = " ".join(part for part in parts if part)
        detail = WHITESPACE_PATTERN.sub(" ", safe_report(detail)).strip()
        raise ValidationFailure(
            f"The IL2CPP allocation player failed {failed} case(s); the run result is {detail}."
        )
    passed = assert_passing_nunit_result(root, "test-suite", "IL2CPP allocation")
    for line in tier_two_report:
        print(line, flush=True)
    # An explicit or ignored case is skipped under a passing root, and so would go unmeasured.
    if root.get("skipped") != "0":
        raise ValidationFailure(
            f"The IL2CPP allocation player skipped {root.get('skipped')} case(s); every suite case must run."
        )
    for fixture in ALLOCATION_FIXTURES:
        if not any(
            suite.get("type") == "TestFixture"
            and suite.get("name") == fixture
            and any(case.get("result") == "Passed" for case in suite.iter("test-case"))
            for suite in root.iter("test-suite")
        ):
            raise ValidationFailure(f"The IL2CPP allocation player ran no {fixture} case.")
    for control in POSITIVE_CONTROLS:
        if not any(
            case.get("name") == control and case.get("result") == "Passed"
            for case in root.iter("test-case")
        ):
            raise ValidationFailure(
                f"The IL2CPP allocation player did not pass its positive control: {control}"
            )
    if not tier_two_report:
        raise ValidationFailure(
            "The IL2CPP allocation player did not report its CrossPlatformTier2 non-bit-exact summary."
        )
    for line in _measurements(root, "IL2CPP"):
        print(line, flush=True)
    print(
        f"IL2CPP allocation suite: {passed} case(s) passed in {len(ALLOCATION_FIXTURES)} "
        f"fixture(s), with {len(POSITIVE_CONTROLS)} positive control(s).",
        flush=True,
    )
    return passed


def _run_allocation_player(build_path: Path, artifacts_path: Path) -> None:
    """Run the IL2CPP allocation player headless and judge the result it writes."""
    results_path = artifacts_path / "il2cpp-results.xml"
    log_path = artifacts_path / "il2cpp-player.log"
    # The player needs no license, so it gets no credentials.
    environment = {key: value for key, value in os.environ.items() if key not in CREDENTIALS}
    environment["DXAUDIO_PLAYER_RESULTS"] = str(results_path)
    command = [
        str(build_path / ALLOCATION_PLAYER),
        "-batchmode",
        "-nographics",
        "-logFile",
        str(log_path),
    ]
    started = time.monotonic()
    observation = invoke_unity(
        command,
        environment,
        log_path,
        artifacts_path / "il2cpp-player-observation.json",
        ALLOCATION_RUN_SECONDS,
        0,
        0,
        False,
    )
    print(
        f"IL2CPP allocation player time: {time.monotonic() - started:.0f} s.",
        flush=True,
    )
    if observation.origin == "wall-timeout":
        write_redacted_tail(log_path)
        raise ValidationFailure(
            f"The IL2CPP allocation player did not exit within {ALLOCATION_RUN_SECONDS:.0f} seconds."
        )
    if not results_path.is_file():
        write_redacted_tail(log_path)
        raise ValidationFailure(
            f"The IL2CPP allocation player wrote no result (exit code {observation.exit_code})."
        )
    check_allocation_result(parse_nunit_result(results_path))
    # A crash after the callback wrote a passing result is still a failed run.
    if observation.exit_code != 0:
        write_redacted_tail(log_path)
        raise ValidationFailure(
            f"The IL2CPP allocation player passed its cases but exited with code {observation.exit_code}."
        )


def _validate_capture_png(path: Path, dimensions: tuple[object, object]) -> tuple[bytes, bytes]:
    data = path.read_bytes()
    if len(data) < 33 or data[:8] != b"\x89PNG\r\n\x1a\n" or data[8:16] != b"\x00\x00\x00\x0dIHDR":
        raise ValueError(f"{path.name} is missing a complete PNG header")
    width, height, bits, color, compression, filtering, interlace = struct.unpack(
        ">IIBBBBB", data[16:29]
    )
    if (width, height) != dimensions or not (width and height):
        raise ValueError(f"{path.name} dimensions differ from the receipt")
    if (bits, color, compression, filtering, interlace) != (8, 2, 0, 0, 0):
        raise ValueError(f"{path.name} must be a noninterlaced RGB24 PNG")

    pixels = bytearray()
    offset = 8
    complete = False
    while offset + 12 <= len(data):
        length, kind = struct.unpack(">I4s", data[offset : offset + 8])
        payload_end = offset + 8 + length
        if len(data) < payload_end + 4:
            break
        checksum = struct.unpack(">I", data[payload_end : payload_end + 4])[0]
        if zlib.crc32(data[offset + 4 : payload_end]) != checksum:
            raise ValueError(f"{path.name} has a damaged PNG chunk")
        if kind == b"IDAT":
            pixels.extend(data[offset + 8 : payload_end])
        offset = payload_end + 4
        if kind == b"IEND":
            complete = length == 0 and offset == len(data)
            break
    if not complete or not pixels:
        raise ValueError(f"{path.name} does not contain a complete PNG image")

    stride = width * 3 + 1
    expected = height * stride
    decoder = zlib.decompressobj()
    scanlines = decoder.decompress(pixels, expected + 1)
    if (
        not decoder.eof
        or decoder.unused_data
        or len(scanlines) != expected
        or any(value > 4 for value in scanlines[::stride])
    ):
        raise ValueError(f"{path.name} has invalid PNG image data")
    return data, scanlines


# Hash checkout contents. Modification times change on checkout and commit dates on a squash.
CAPTURE_RENDERER = ".net-tests/UnityValidation/GraphCanvasCapture.cs"
MANUAL_SOURCES = (
    CAPTURE_RENDERER,
    "Editor/DxAudio.uss",
    "Editor/DxAudioEditorTheme.cs",
    "Editor/DxAudioStudioWindow.cs",
    "Editor/StudioTakes.cs",
    "Editor/StudioVariation.cs",
    "Editor/StudioAudition.cs",
    "Editor/MixMonitorWaveforms.cs",
    "Editor/DxAudioInspectorUi.cs",
    "Editor/DxAudioAssetDetails.cs",
    "Editor/DxAudioValidation.cs",
    "Editor/DxAudioProblemSettings.cs",
    "Editor/SfxCueEditor.cs",
    "Editor/DxAudioAuthoringWindow.cs",
    "Editor/DspGraphBudgetBar.cs",
    "Editor/DspGraphCanvas.cs",
    "Editor/DspGraphWireRouter.cs",
    "Editor/DspGraphEdits.cs",  # Resolves edge endpoints and the knob rows in module cards.
    "Editor/DspGraphMinimap.cs",
    "Editor/DspGraphSpectrumView.cs",
    "Editor/DspGraphNodeMeter.cs",
    "Editor/DspAuditionPanel.cs",
)
MANUAL_CAPTURES = {
    "cue-authoring.png": "cue-authoring.png",
    "dsp-graph.png": "overview.png",
}
MANUAL_DIMENSIONS = (1920, 1080)


def _sha256(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def _fingerprints(root: Path, paths: Sequence[str]) -> dict[str, str]:
    return {path: _sha256(root / path) for path in paths}


def record_manual_captures(
    root: Path, canvas: Path, report: dict[str, object], sources: dict[str, str]
) -> None:
    """Package the two rendered windows and their exact inputs beside the graph measurements."""
    output = canvas / "manual"
    dimensions = (report["width"], report["height"])
    try:
        for name in MANUAL_CAPTURES.values():
            _validate_capture_png(canvas / name, dimensions)
        if _fingerprints(root, MANUAL_SOURCES) != sources:
            raise ValueError("manual screenshot sources changed during capture")
        output.mkdir(exist_ok=True)
        for name, original in MANUAL_CAPTURES.items():
            shutil.copyfile(canvas / original, output / name)
        provenance = {key: report[key] for key in ("revision", "unity", "skin", "graphicsApi")}
        provenance["capturedAt"] = _utc_text(datetime.now(UTC))
        _write_json(
            output / "capture-manifest.json",
            {
                "schema": 1,
                "captures": {Path(name).stem: list(dimensions) for name in MANUAL_CAPTURES},
                "provenance": provenance,
                "sources": sources,
                "sha256": _fingerprints(output, tuple(MANUAL_CAPTURES)),
            },
        )
    except (ValueError, OSError, zlib.error) as error:
        raise ValidationFailure(f"Cannot record manual captures: {error}") from error


def _check_capture_origin(report: dict[str, object]) -> None:
    for key in ("unity", "graphicsApi", "skin", "revision"):
        field = report.get(key)
        if not isinstance(field, str) or not field.strip():
            raise ValueError(f"missing {key}")
    if re.fullmatch(r"[0-9a-f]{40}", cast("str", report["revision"])) is None:
        raise ValueError("the receipt needs a full Git revision")
    if UNITY_VERSION_PATTERN.fullmatch(cast("str", report["unity"])) is None:
        raise ValueError("invalid Unity version")
    if report["graphicsApi"] == "Null":
        raise ValueError("Unity ran without graphics")
    if report["skin"] not in ("light", "dark"):
        raise ValueError("unknown editor skin")


def check_manual_captures(options: argparse.Namespace) -> int:
    """Verify the published PNGs against their original capture inputs on any checkout."""
    root = Path(options.package_root)
    images = root / "Documentation~/images"
    manifest = images / "capture-manifest.json"
    try:
        raw: object = json.loads(manifest.read_text(encoding="utf-8"))
        if not isinstance(raw, dict):
            raise ValueError("expected a JSON object")
        report = cast("dict[str, object]", raw)
        schema = report.get("schema")
        if type(schema) is not int or schema != 1:
            raise ValueError("invalid capture schema")
        if report.get("captures") != {
            Path(name).stem: list(MANUAL_DIMENSIONS) for name in MANUAL_CAPTURES
        }:
            raise ValueError("invalid capture names or dimensions")
        provenance = report.get("provenance")
        if not isinstance(provenance, dict):
            raise ValueError("missing provenance")
        origin = cast("dict[str, object]", provenance)
        _check_capture_origin(origin)
        datetime.strptime(str(origin.get("capturedAt")), "%Y-%m-%dT%H:%M:%S%z")
        for name in MANUAL_CAPTURES:
            _validate_capture_png(images / name, MANUAL_DIMENSIONS)
        for section, actual in (
            ("sources", _fingerprints(root, MANUAL_SOURCES)),
            ("sha256", _fingerprints(images, tuple(MANUAL_CAPTURES))),
        ):
            expected = report.get(section)
            if not isinstance(expected, dict):
                raise ValueError(f"missing {section} list")
            hashes = cast("dict[str, object]", expected)
            if hashes.keys() != actual.keys():
                raise ValueError(f"incomplete {section} list")
            changed = [name for name, digest in actual.items() if hashes[name] != digest]
            if changed:
                raise ValueError(f"changed since capture: {', '.join(changed)}")
    except (ValueError, OSError, zlib.error) as error:
        raise ValidationFailure(
            f"Invalid {manifest.name}: {error}. Refresh the images with Unity Tests (capture_graphics)."
        ) from error
    print(f"Manual captures match the recorded sources from {origin['revision']}.")
    return 0


def _graph_capture_report(directory: Path) -> dict[str, object]:
    try:
        parsed: object = json.loads((directory / "report.json").read_text(encoding="utf-8"))
        if not isinstance(parsed, dict):
            raise ValueError("the receipt must be a JSON object")
        report = cast("dict[str, object]", parsed)
        _check_capture_origin(report)
        for key in ("graphicsDevice", "processor"):
            field = report.get(key)
            if not isinstance(field, str) or not field.strip():
                raise ValueError(f"missing {key}")
        if (report.get("nodes"), report.get("edges"), report.get("modules")) != (
            16,
            32,
            8,
        ):
            raise ValueError("the fixture needs 16 nodes, 32 edges, and eight modules")
        for name in ("overview.png", "module.png"):
            _validate_capture_png(directory / name, (report.get("width"), report.get("height")))
        for mode in ("stationary", "moving"):
            raw_sample = report.get(mode)
            if not isinstance(raw_sample, dict):
                raise ValueError(f"missing {mode} repaint measurements")
            sample = cast("dict[str, object]", raw_sample)
            if sample.get("frames") != 300:
                raise ValueError(f"missing 300 {mode} repaint measurements")
            statistics: list[float] = []
            for statistic in ("medianMs", "p95Ms", "maximumMs"):
                value = sample.get(statistic)
                if (
                    not isinstance(value, (int, float))
                    or isinstance(value, bool)
                    or not math.isfinite(value)
                    or value <= 0
                ):
                    raise ValueError(f"invalid {mode} {statistic}")
                statistics.append(value)
            if statistics != sorted(statistics):
                raise ValueError(f"inconsistent {mode} repaint statistics")
    except (OSError, OverflowError, ValueError, zlib.error) as error:
        raise ValidationFailure(f"Invalid graph canvas capture at {directory}: {error}") from error
    return report


# Unity writes physical pixels for the script's fixed fixture at 1x. Controls inside
# content stay in scroll coordinates in narrow views. The toolbar never scrolls.
STUDIO_VIEWS = {
    "cue-authoring.png": MANUAL_DIMENSIONS,
    "studio.png": (1440, 940),
    "studio-alternate.png": (1440, 940),
    "cue-focus.png": (1440, 940),
    "take-focus.png": (1440, 940),
    "filtered.png": (1440, 940),
    "laptop.png": (1280, 720),
    "narrow.png": (760, 620),
    "problems.png": (760, 620),
    "minimum.png": (680, 400),
}


class _StudioBounds(NamedTuple):
    left: float
    top: float
    right: float
    bottom: float

    def contains(self, box: _StudioBounds) -> bool:
        return (
            self.left - 0.5 <= box.left
            and box.right <= self.right + 0.5
            and self.top - 0.5 <= box.top
            and box.bottom <= self.bottom + 0.5
        )

    def overlaps(self, box: _StudioBounds) -> bool:
        return max(self.left, box.left) + 0.5 < min(self.right, box.right) and max(
            self.top, box.top
        ) + 0.5 < min(self.bottom, box.bottom)

    def check_position(self, key: str, saved: _StudioBounds, scroll: float = 0) -> None:
        expected = _StudioBounds(saved.left, saved.top - scroll, saved.right, saved.bottom - scroll)
        if any(abs(a - b) > 1 for a, b in zip(expected, self, strict=True)):
            raise ValueError(f"{key} moved to {self}, expected {expected}")


def _validate_studio_view(name: str, images: dict[str, dict[str, _StudioBounds]]) -> None:
    boxes = images[name]
    wide = images["cue-authoring.png"]
    width, height = STUDIO_VIEWS[name]
    # Use the short fixture labels at 1x. Allow four pixels of font variation on
    # auto-sized buttons. The search box alone may contract on narrow screens.
    header = {
        "toolbar-Create...": (64, 25),
        "search": (84, 26),
        "tabs": (202, 26),
        "toolbar-Refresh": (60, 25),
        "studio-jump": (108, 25),
    }
    tabs = {
        "toolbar-SFX": (40, 22),
        "toolbar-Music": (50, 22),
        "toolbar-Ducks": (52, 22),
        "toolbar-Effects": (56, 22),
    }
    takes = {f"take-{number}": (129, 96) for number in range(5)}
    # Variation and falloff each need 316 px plus margins. Keep the
    # shortest measured 1x heights so the last falloff line stays visible.
    side_by_side = width >= 1280
    controls = {
        "studio-title": (150, 20),
        **takes,
        "settings": (652, 347) if side_by_side else (326, 670),
        "studio-play": (250, 44),
        "studio-next": (68, 22),
        "studio-problems": (250, 120),
    }
    minimum = {
        **header,
        **tabs,
        **controls,
        "viewport": (1, 1),
        "content": (1, 1),
        "horizontal": (0, 0),
        "studio-problem-count": (84, 18),
    }
    if minimum.keys() != boxes.keys():
        raise ValueError(f"unexpected or missing controls {sorted(minimum.keys() ^ boxes.keys())}")
    for key, rect in boxes.items():
        w, h = minimum[key]
        if (
            not all(math.isfinite(f) for f in rect)
            or rect.right < rect.left
            or rect.bottom < rect.top
        ):
            raise ValueError(f"invalid {key} bounds {rect}")
        if rect.right - rect.left < w - 0.5 or rect.bottom - rect.top < h - 0.5:
            raise ValueError(f"clipped {key} {rect} below {w} x {h}")
        if key == "horizontal" and (rect.right != rect.left or rect.bottom != rect.top):
            raise ValueError(f"unexpected horizontal scrollbar {rect}")

    for key in (
        *tabs,
        "tabs",
        "toolbar-Create...",
        "toolbar-Refresh",
        "studio-jump",
        "studio-next",
    ):
        ref, actual = wide[key], boxes[key]
        if (
            actual.right - actual.left < ref.right - ref.left - 1
            or actual.bottom - actual.top < ref.bottom - ref.top - 1
        ):
            raise ValueError(f"compressed {key} {actual} from {ref}")

    def inside(container: _StudioBounds, keys: Iterable[str]) -> None:
        for key in keys:
            if not container.contains(boxes[key]):
                raise ValueError(f"{key} bounds {boxes[key]} leave {container}")

    for group in (header, tabs, controls):
        for first, second in itertools.combinations(group, 2):
            if boxes[first].overlaps(boxes[second]):
                raise ValueError(f"{first} overlaps {second}")
    viewport = boxes["viewport"]
    content = boxes["content"]
    inside(_StudioBounds(0, 0, width, height), ("viewport",))
    inside(_StudioBounds(0, 0, width, viewport.top), header)
    inside(boxes["tabs"], tabs)
    inside(
        _StudioBounds(viewport.left, content.top, viewport.right, content.bottom),
        ("content",),
    )
    if content.top > viewport.top + 0.5 or (
        name != "problems.png" and content.top < viewport.top - 0.5
    ):
        raise ValueError(f"unexpected scroll position {content} in {viewport}")
    inside(content, controls)
    inside(boxes["studio-problems"], ("studio-problem-count",))
    # This fixture shows one finding with Fix and Silence, using 96 to
    # 108 px below the count. A visible count alone can hide both actions.
    if boxes["studio-problems"].bottom - boxes["studio-problem-count"].bottom < 88:
        raise ValueError("clipped finding or actions below studio-problem-count")
    if side_by_side:
        inside(viewport, controls)
        if max(boxes[key].top for key in takes) - min(boxes[key].top for key in takes) > 0.5:
            raise ValueError("take cards do not fit in one row")
        # Focus, search and palette can change the drawing without moving the controls.
        if name != "studio.png" and STUDIO_VIEWS[name] == STUDIO_VIEWS["studio.png"]:
            for key, rect in boxes.items():
                rect.check_position(key, images["studio.png"][key])
    elif name == "problems.png":
        inside(viewport, ("studio-problems", "studio-play", "studio-next"))
        # Jump scrolls the same 760 x 620 window. The toolbar stays still.
        initial = images["narrow.png"]
        distance = initial["content"].top - content.top
        if distance <= 0.5 or content.bottom < viewport.bottom - 0.5:
            raise ValueError(f"invalid jump scroll {content} in {viewport}")
        for key, rect in boxes.items():
            dy = distance if key in controls or key in ("content", "studio-problem-count") else 0
            rect.check_position(key, initial[key], dy)
    else:
        inside(viewport, ("studio-title", "take-0"))


def _validate_studio(directory: Path) -> None:
    # The candidate capture must demonstrate every layout. A historical
    # baseline may predate Studio and can still supply matched graph timings.
    images: dict[str, dict[str, _StudioBounds]] = {name: {} for name in STUDIO_VIEWS}
    try:
        with (directory / "studio-bounds.csv").open(encoding="utf-8-sig", newline="") as stream:
            reader = csv.reader(stream, strict=True)
            if next(reader, None) != [
                "image",
                "control",
                "left",
                "top",
                "right",
                "bottom",
            ]:
                raise ValueError("missing Studio layout header")
            for row in reader:
                if len(row) != 6:
                    raise ValueError(f"expected six columns on line {reader.line_num}")
                image, key, left, top, right, bottom = row
                if image not in images or key in images[image]:
                    raise ValueError(f"unexpected or duplicate control {image} {key}")
                try:
                    images[image][key] = _StudioBounds(
                        float(left), float(top), float(right), float(bottom)
                    )
                except ValueError as error:
                    raise ValueError(f"{image} {key} at line {reader.line_num}: {error}") from error
        for image in images:
            try:
                _validate_studio_view(image, images)
            except ValueError as error:
                raise ValueError(f"{image} {error}") from error
        seen: dict[str, str] = {}
        sizes: set[int] = set()
        for image, dimensions in STUDIO_VIEWS.items():
            # Each state has a visible change, even between two keyboard focus targets.
            data, _ = _validate_capture_png(directory / image, dimensions)
            sizes.add(len(data))
            digest = hashlib.sha256(data).hexdigest()
            if digest in seen:
                raise ValueError(f"{image} repeats {seen[digest]}")
            seen[digest] = image
        # The render target starts with graph views. Those may repeat each
        # other but must never replace a Studio frame. Only read possible matches.
        for path in directory.glob("*.png"):
            if path.name not in STUDIO_VIEWS and path.stat().st_size in sizes:
                repeated = seen.get(_sha256(path))
                if repeated is not None:
                    raise ValueError(f"{repeated} repeats {path.name}")
    except (ValueError, OSError, csv.Error, zlib.error) as error:
        raise ValidationFailure(f"Invalid Studio capture at {directory}: {error}") from error


def _monitor_rows(value: object, label: str) -> list[dict[str, object]]:
    if isinstance(value, list) and all(
        isinstance(row, dict) for row in cast("list[object]", value)
    ):
        return cast("list[dict[str, object]]", value)
    raise ValueError(f"expected an array of {label}")


def _monitor_level(value: object, target: float) -> bool:
    return type(value) in (float, int) and math.isclose(cast("float", value), target, abs_tol=1e-6)


def _check_monitor_mix(frame: dict[str, object], index: int) -> None:
    decks = _monitor_rows(frame.get("decks"), "decks")
    fade = min(1.0, max(0.0, (index - 138) / 46))
    expected = [(1, "Cave", 1 - fade), (2, "Chase", fade)]
    active = [deck for deck in expected if deck[2] > 0]
    if len(active) != len(decks) or any(
        type(deck.get("slot")) is not int
        or deck["slot"] != slot
        or deck.get("track") != name
        or not _monitor_level(deck.get("fade"), level)
        for deck, (slot, name, level) in zip(decks, active, strict=True)
    ):
        raise ValueError(f"unexpected music crossfade at frame {index}")

    count = 0 if index < 60 else 2 if 144 <= index < 178 else 1
    holds = _monitor_rows(frame.get("duckHolds"), "duck holds")
    if (
        frame.get("hasDuckGain") is not True
        or not _monitor_level(frame.get("duckGain"), (1, 0.5, 0.35)[count])
        or type(frame.get("omittedDuckHolds")) is not int
        or frame["omittedDuckHolds"] != 0
        or any(type(hold.get(k)) is not int for hold in holds for k in ("id", "row"))
        or holds
        != [
            {"row": 1, "reason": "Dialogue", "id": 1},
            {"row": 2, "reason": "Pause", "id": 2},
        ][:count]
    ):
        raise ValueError(f"unexpected active ducks at frame {index}")


def expected_monitor_voices(index: int) -> list[dict[str, object]]:
    # Each interval includes the first frame and excludes the end. Slots use the export's one-based indices.
    spans = (
        (1, "Wind", 0, 201),
        (2, "Step", 4, 30),
        (2, "Step", 60, 86),
        (2, "Step", 116, 142),
        (2, "Step", 172, 198),
        (3, "Chime", 16, 78),
        (3, "Chime", 122, 171),
        (4, "Growl", 20, 92),
        (5, "Coin", 40, 56),
        (5, "Coin", 92, 108),
        (5, "Coin", 144, 160),
        (6, "Land", 0, 52),
        (6, "Hit", 52, 172),
        (7, "Torch", 92, 201),
        (8, "Step", 10, 54),
        (8, "Step", 128, 169),
        (9, "Debris", 72, 132),
        (10, "Strike", 146, 201),
        (11, "Jump", 30, 55),
        (11, "Jump", 156, 201),
    )
    voices: list[dict[str, object]] = []
    for slot, name, start, end in spans:
        if start <= index < end:
            held = slot in (1, 7)
            paused = slot == 4 and index >= 66
            elapsed = 46 if paused else index - start
            voices.append(
                {
                    "slot": slot,
                    "clip": name,
                    "clipSeconds": ((elapsed % 40) if held else elapsed) / 20,
                    "held": held,
                    "paused": paused,
                    "playing": not paused,
                    "priority": "High" if name == "Hit" else "Medium",
                }
            )
    return voices


def _check_monitor_voices(frame: dict[str, object], index: int) -> None:
    voices = _monitor_rows(frame.get("voices"), "voices")
    expected = expected_monitor_voices(index)
    if len(voices) != len(expected):
        raise ValueError(f"expected {len(expected)} voices at frame {index}")
    for voice, target in zip(voices, expected, strict=True):
        if (
            type(voice.get("slot")) is not int
            or voice["slot"] != target["slot"]
            or voice.get("clip") != target["clip"]
            or voice.get("priority") != target["priority"]
            or any(voice.get(key) is not target[key] for key in ("playing", "held", "paused"))
            or not _monitor_level(voice.get("clipSeconds"), cast("float", target["clipSeconds"]))
        ):
            raise ValueError(f"expected {target['clip']} on slot {target['slot']} at frame {index}")


def _check_monitor_timeline(data: object) -> None:
    if not isinstance(data, dict):
        raise ValueError("missing capture")
    report = cast("dict[str, object]", data)
    for key, expected in (("version", 1), ("voiceSlots", 16), ("cursor", 162)):
        value = report.get(key)
        if type(value) is not int or value != expected:
            raise ValueError(f"expected {key}={expected}")

    events = {76: "NotPlayable", 90: "Throttled", 108: "LoopLimit"}
    if (
        any(
            type(row.get("count")) is not int
            for row in _monitor_rows(report.get("dropTotals"), "drop totals")
        )
        or report.get("dropTotals")
        != [{"reason": reason, "count": 1} for reason in events.values()]
        or report.get("silencedReasons") != ["Throttled"]
    ):
        raise ValueError("expected three drops with Throttled silenced")
    frames = _monitor_rows(report.get("frames"), "frames")
    if len(frames) != 201:
        raise ValueError("expected ten seconds at 20 Hz, including both endpoints")
    for index, frame in enumerate(frames):
        drops = [{"reason": events[index], "count": 1}] if index in events else []
        if (
            type(frame.get("seconds")) not in (int, float)
            or frame.get("seconds") != index / 20
            or frame.get("startsSegment") is not (index == 0)
            or any(
                type(row.get("count")) is not int
                for row in _monitor_rows(frame.get("drops"), "drops")
            )
            or frame.get("drops") != drops
        ):
            raise ValueError(f"unexpected time, segment or drops at frame {index}")

        _check_monitor_mix(frame, index)
        _check_monitor_voices(frame, index)


def monitor_capture_hashes(directory: Path) -> dict[str, str]:
    """Check the paused Monitor fixture and identify the files by their contents."""
    try:
        timeline = (directory / "monitor.json").read_bytes()
        _check_monitor_timeline(json.loads(timeline.decode("utf-8-sig")))
        images: dict[str, str] = {}
        views: set[bytes] = set()
        for name in ("monitor", "monitor-repeat", "monitor-scrub", "monitor-mix"):
            png = directory / (name + ".png")
            data, scanlines = _validate_capture_png(png, (1440, 1080))
            images[png.name] = hashlib.sha256(data).hexdigest()
            # Unity compares raw RGB. Ignore metadata and compression when rechecking the archive.
            views.add(hashlib.sha256(scanlines).digest())
        if images["monitor.png"] != images["monitor-repeat.png"]:
            raise ValueError("repainting the paused selection changed its image")
        if len(views) != 3:
            raise ValueError("expected different images after scrubbing and scrolling to the mixer")
        return {**images, "monitor.json": hashlib.sha256(timeline).hexdigest()}
    except (OSError, OverflowError, RecursionError, ValueError, zlib.error) as error:
        raise ValidationFailure(f"Invalid Mix Monitor capture at {directory}: {error}") from error


def compare_graph_canvas(options: argparse.Namespace) -> int:
    before = _graph_capture_report(Path(options.before))
    after = _graph_capture_report(Path(options.after))
    for key in (
        "unity",
        "graphicsApi",
        "graphicsDevice",
        "processor",
        "skin",
        "width",
        "height",
    ):
        if before[key] != after[key]:
            raise ValidationFailure(f"Graph canvas captures differ in {key}.")
    if before["revision"] == after["revision"]:
        raise ValidationFailure("Graph canvas comparison requires two revisions.")
    for mode in ("stationary", "moving"):
        baseline = cast("dict[str, float]", before[mode])
        candidate = cast("dict[str, float]", after[mode])
        print(
            f"{mode} repaint, maximum: {baseline['maximumMs']:.3f} ms before, "
            f"{candidate['maximumMs']:.3f} ms after",
            flush=True,
        )
    if any(
        cast("dict[str, float]", after[mode])["maximumMs"] > 4.0
        for mode in ("stationary", "moving")
    ):
        raise ValidationFailure("The graph canvas exceeded the 4 ms repaint budget.")
    _validate_studio(Path(options.after))
    if monitor_capture_hashes(Path(options.after)) != after.get("monitor"):
        raise ValidationFailure("Files differ from the Monitor capture recorded at rendering.")
    return 0


def run(options: argparse.Namespace) -> int:
    """Create the disposable project and validate one Unity run."""
    unity_version = options.unity_version
    runner_temp = require_editor(options)
    if not options.package_root:
        raise ValidationFailure("PackageRoot is required.")

    run_label = run_name(unity_version, options.label)
    artifacts_path = Path(runner_temp) / f"dxaudio-results-{run_label}"
    if artifacts_path.exists():
        shutil.rmtree(artifacts_path)
    artifacts_path.mkdir(parents=True)
    selected = [
        candidate
        for candidate, wanted in (
            (WEBGL_BUILD, options.webgl_build),
            (IL2CPP_BUILD, options.il2cpp_allocations),
            (ANDROID_BUILD, options.android_build),
        )
        if wanted
    ]
    if len(selected) > 1:
        raise ValidationFailure(
            "Pass one player build: --webgl-build, --il2cpp-allocations, or --android-build."
        )
    build = selected[0] if selected else None
    capture_mode = bool(options.graph_canvas_capture)
    # UUM-135237 is fixed in 6000.5.8f1. This runner still has the affected patch.
    in_process = unity_version == "6000.5.2f1"
    log_name = (
        "graph-canvas.log" if capture_mode else f"{build.prefix}.log" if build else "editmode.log"
    )
    results_path = artifacts_path / "editmode-results.xml"
    log_path = artifacts_path / log_name

    project_path = Path(runner_temp) / f"dxaudio-unity-{run_label}"
    if project_path.exists():
        shutil.rmtree(project_path)
    packages_path = project_path / "Packages"
    settings_path = project_path / "ProjectSettings"
    assets_path = project_path / "Assets"
    for path in (assets_path, packages_path, settings_path):
        path.mkdir(parents=True, exist_ok=True)

    package_root = Path(options.package_root).resolve()
    manifest = _manifest_dependencies(options.dxmessaging_version)
    player_smoke = options.archive_smoke or options.integration_player_smoke
    import_smoke = bool(options.unity_import_archive)
    edit_mode = not (player_smoke or import_smoke or build or capture_mode)
    if capture_mode and (
        player_smoke
        or import_smoke
        or build
        or options.with_unity_helpers
        or options.dxmessaging_version
    ):
        raise ValidationFailure("Graph canvas capture runs on its own.")
    if options.with_unity_helpers and (player_smoke or import_smoke or build):
        raise ValidationFailure("Unity Helpers validation requires EditMode.")
    if build and (player_smoke or import_smoke or options.dxmessaging_version):
        raise ValidationFailure(
            f"The {build.kind} build runs on its own, without the archive, import, or DxMessaging "
            "modes."
        )
    # Only the tooling checkout can tie every manual screenshot input to one revision.
    manual_sources = (
        _fingerprints(package_root, MANUAL_SOURCES)
        if capture_mode and package_root == TOOLING_ROOT
        else None
    )
    build_args: list[str] = []
    smoke_args: list[str] = []
    receipt = ""
    smoke_timeout = 0.0
    staged_package = project_path / "DxAudio"
    if options.unity_import_archive or player_smoke:
        smoke_args, receipt, smoke_timeout = _run_smoke(
            options, package_root, assets_path, packages_path, manifest
        )
    elif build:
        build_args = (
            _stage_player_build(build, package_root, project_path, assets_path, manifest)
            if build.method
            else _stage_allocation_player(
                package_root, project_path, assets_path, artifacts_path, manifest
            )
        )
        receipt = build.receipt
    else:
        sample_path = assets_path / "Samples"
        docs_path = assets_path / "DocSnippets"
        prepare_script = TOOLING_ROOT / "scripts/unity/prepare-package.py"
        prepare_args = [
            sys.executable,
            str(prepare_script),
            "--source",
            str(package_root),
            "--destination",
            str(staged_package),
            "--sample-destination",
            str(sample_path),
            "--docs-destination",
            str(docs_path),
        ]
        if options.dxmessaging_version:
            prepare_args.append("--with-integration")
        if capture_mode:
            prepare_args.append("--capture-monitor")
        if in_process and edit_mode:
            prepare_args.append("--drain-import-workers")
        staged = subprocess.run(  # noqa: S603 - fixed interpreter and repository script.
            prepare_args,
            cwd=package_root,
            capture_output=True,
            text=True,
            errors="replace",
            check=False,
        )
        if staged.returncode != 0:
            raise ValidationFailure(
                "Could not stage the analysis package (exit code "
                f"{staged.returncode}).\n{staged.stdout}\n{staged.stderr}"
            )
        dependencies = manifest["dependencies"]
        if not isinstance(dependencies, dict):
            raise ValidationFailure("The package manifest has no dependency table.")
        dependencies["com.wallstop-studios.dxaudio"] = "file:../DxAudio"
        if options.with_unity_helpers:
            for package, version in _stage_unity_helpers(project_path, staged_package).items():
                dependencies[package] = version
        dependencies["com.unity.test-framework"] = "1.4.6"
        if edit_mode:
            dependencies["com.unity.modules.physics"] = "1.0.0"
            dependencies["com.unity.modules.physics2d"] = "1.0.0"
        manifest["testables"] = ["com.wallstop-studios.dxaudio"]
    # Other worktrees can supply their own fixture. Older baselines have none.
    monitor_staged = (
        capture_mode and (staged_package / "Tests/Editor/MixMonitorFixture.cs").is_file()
    )
    if capture_mode:
        editor = assets_path / "Editor"
        editor.mkdir()
        renderer = editor / Path(CAPTURE_RENDERER).name
        # The package's own file: this checkout's may call an API that a baseline does not have.
        shutil.copyfile(package_root / CAPTURE_RENDERER, renderer)
        if manual_sources is not None:
            # Check the staged bytes too, in case an edit was reverted while the files copied.
            for name, digest in manual_sources.items():
                staged_input = renderer if name == CAPTURE_RENDERER else staged_package / name
                if _sha256(staged_input) != digest:
                    raise ValidationFailure(
                        f"Manual screenshot source changed during staging: {name}"
                    )
        (assets_path / "DxAudioCaptureTheme.tss").write_text(
            '@import url("unity-theme://default");\n', encoding="utf-8"
        )
        dependencies = cast("dict[str, str]", manifest["dependencies"])
        dependencies["com.unity.modules.imageconversion"] = "1.0.0"
        receipt = "DxAudio graph canvas capture passed."
    if options.dxmessaging_version:
        dependencies = manifest["dependencies"]
        if not isinstance(dependencies, dict):
            raise ValidationFailure("The package manifest has no dependency table.")
        dependencies["com.wallstop-studios.dxmessaging"] = options.dxmessaging_version
    docs_inputs = {}
    if not (import_smoke or build or capture_mode):
        docs_inputs = _documentation_inputs(
            assets_path / "DocSnippets",
            with_integration=bool(options.dxmessaging_version),
        )
    _write_json(packages_path / "manifest.json", manifest)
    (settings_path / "ProjectVersion.txt").write_text(
        f"m_EditorVersion: {unity_version}\n", encoding="utf-8"
    )

    unity_args = [
        "-batchmode",
        *([] if capture_mode else ["-nographics"]),
        "-projectPath",
        str(project_path),
        "-logFile",
        str(log_path),
        # After `activate`, the editor uses the license that is already active on this runner.
        *([] if options.activated else credential_args()),
    ]
    # UUM-135237: killing an import worker during shutdown can corrupt the editor heap.
    # UUM-150028: both the target and the standby count have a minimum of one.
    if in_process:
        unity_args.extend(
            [
                "-refreshImportMode",
                "InProcess",
                "-standbyWorkerCount",
                "1",
                "-idleWorkerShutdownDelay",
                "100",
            ]
        )
    paired_label = ""
    if import_smoke or player_smoke:
        unity_args.extend(smoke_args)
        editor_timeout = smoke_timeout
    elif capture_mode:
        unity_args.extend(
            [
                "-executeMethod",
                "WallstopStudios.DxAudio.Validation.GraphCanvasCapture.Run",
                "-quit",
            ]
        )
        editor_timeout = float(options.editor_timeout_seconds)
    elif build:
        unity_args.extend(build_args)
        editor_timeout = float(min(options.editor_timeout_seconds, build.seconds))
    else:
        if in_process:
            unity_args.extend(["-desiredWorkerCount", "1", "-executeMethod", EDIT_MODE_RUN])
        else:
            unity_args.append("-runTests")
        unity_args.extend(["-testPlatform", "EditMode", "-testResults", str(results_path)])
        if os.environ.get("DXAUDIO_CONCURRENT_WORKER") == "1":
            paired_label = options.label
            if paired_label not in PAIRED_PROBES:
                raise ValidationFailure(f"Unknown concurrent EditMode project {paired_label}.")
            unity_args.extend(["-testCategory", PAIRED_PROBES[paired_label][0]])
        editor_timeout = float(options.editor_timeout_seconds)

    command = editor_command(Path(options.unity_editor_path), unity_args)
    environment = dict(os.environ)
    environment["UNITY_VERSION"] = unity_version
    environment["DXMESSAGING_VERSION"] = options.dxmessaging_version
    environment["DXAUDIO_WITH_UNITY_HELPERS"] = "1" if options.with_unity_helpers else ""
    if options.unity_import_archive:
        environment["DXAUDIO_UNITYPACKAGE"] = options.unity_import_archive
    if build:
        environment["DXAUDIO_PLAYER_OUTPUT"] = str(artifacts_path / build.folder)
    if capture_mode:
        git_executable = shutil.which("git")
        if git_executable is None:
            raise ValidationFailure("Git is required to identify the capture revision.")
        resolved = subprocess.run(  # noqa: S603 - fixed Git query in the staged source repository.
            [git_executable, "rev-parse", "HEAD"],
            cwd=package_root,
            capture_output=True,
            text=True,
            check=False,
            timeout=15,
        )
        revision = resolved.stdout.strip()
        if resolved.returncode != 0 or re.fullmatch(r"[0-9a-f]{40}", revision) is None:
            raise ValidationFailure(
                f"Could not identify the graph capture revision at {package_root}."
            )
        environment["DXAUDIO_CANVAS_CAPTURE"] = str(artifacts_path / "graph-canvas")
        environment["DXAUDIO_CANVAS_REVISION"] = revision

    launched = time.monotonic()
    try:
        observation = invoke_with_retry(
            command,
            environment,
            log_path,
            results_path,
            editor_timeout,
            float(options.activation_retry_budget_seconds),
            options.editor_stall_seconds,
            options.completion_grace_seconds,
            edit_mode,
        )
    except Exception as error:
        write_redacted_tail(log_path)
        raise ValidationFailure(safe_report(str(error))) from error

    write_environment_warnings(log_path)
    if observation.origin == "wall-timeout":
        write_redacted_tail(log_path)
        raise ValidationFailure(f"Unity did not exit within {editor_timeout:.0f} seconds.")
    if observation.origin == "stall-timeout":
        write_redacted_tail(log_path)
        raise ValidationFailure(
            f"Unity produced no log output for {options.editor_stall_seconds} seconds "
            "before completion."
        )
    if observation.origin == "completion-grace":
        print(
            "::warning::Unity reported test completion but required shutdown after its "
            "grace period. The NUnit result remains mandatory.",
            flush=True,
        )
    editor_seconds = time.monotonic() - launched
    exit_code = observation.exit_code or 0
    has_log = log_path.is_file()
    log_text = log_path.read_text(encoding="utf-8", errors="replace") if has_log else ""
    if in_process and edit_mode:
        prefixes = (
            "EditMode started",
            "EditMode ready",
            "EditMode startup",
            "EditMode cleanup",
        )
        for line in log_text.splitlines():
            if line.startswith(prefixes):
                print(safe_report(line), flush=True)
    if exit_code != 0:
        write_redacted_tail(log_path)
        if build:
            _print_build_errors(log_path, build)
        raise ValidationFailure(f"Unity failed with exit code {exit_code}. Log: {log_path}")
    if not has_log:
        raise ValidationFailure("Unity did not write a compiler log.")
    if ANALYZER_FAILURE_PATTERN.search(log_text) is not None:
        write_redacted_tail(log_path)
        raise ValidationFailure("Unity reported an analyzer load failure or exception.")
    if import_smoke or player_smoke:
        _check_receipt(log_path, receipt, import_smoke)
        if player_smoke:
            _check_documentation(
                project_path,
                docs_inputs,
                with_integration=bool(options.dxmessaging_version),
            )
        return 0
    if build:
        _check_receipt(log_path, receipt, import_smoke, f"{build.kind} build")
        if build is WEBGL_BUILD:
            _validate_webgl_build(artifacts_path / build.folder)
        elif build is ANDROID_BUILD:
            _validate_android_build(artifacts_path / build.folder, log_path, editor_seconds)
        else:
            _validate_il2cpp_build(artifacts_path / build.folder, log_path, editor_seconds)
            _run_allocation_player(artifacts_path / build.folder, artifacts_path)
        return 0
    if capture_mode:
        _check_receipt(log_path, receipt, False, "graph canvas capture")
        canvas = artifacts_path / "graph-canvas"
        report = _graph_capture_report(canvas)
        if (
            report["unity"] != unity_version
            or report["revision"] != environment["DXAUDIO_CANVAS_REVISION"]
        ):
            raise ValidationFailure(
                "Graph capture evidence does not match the requested editor and revision."
            )
        if (staged_package / "Tests/Editor/GraphSignalFixture.cs").is_file():
            _validate_capture_png(canvas / "signal-graph.png", (1440, 860))
        if monitor_staged:
            report["monitor"] = monitor_capture_hashes(canvas)
            _write_json(canvas / "report.json", report)
        if manual_sources is not None:
            record_manual_captures(package_root, canvas, report, manual_sources)
        return 0
    if not results_path.is_file():
        write_redacted_tail(log_path)
        raise ValidationFailure(f"Unity did not write an EditMode result file. Log: {log_path}")
    if in_process:
        check_worker_exits(log_text, project_path, observation, run_label)
    try:
        _validate_results(
            results_path,
            options.dxmessaging_version,
            options.with_unity_helpers,
            docs_inputs,
            project_path,
            run_label,
            paired_label,
            in_process,
        )
    except ValidationFailure as error:
        raise ValidationFailure(safe_report(str(error))) from error
    return 0


def require_editor(options: argparse.Namespace) -> Path:
    """Check the inputs that every Unity command needs, and return RUNNER_TEMP."""
    if UNITY_VERSION_PATTERN.fullmatch(options.unity_version) is None:
        raise ValidationFailure(
            "UnityVersion must be an exact editor release, for example 6000.6.7f1."
        )
    if not options.unity_editor_path:
        raise ValidationFailure("UnityEditorPath is required.")
    # An activated run gives Unity no credentials, so it needs none.
    if not getattr(options, "activated", False):
        for name in CREDENTIALS:
            if not os.environ.get(name, "").strip():
                raise ValidationFailure(f"{name} is required.")
    runner_temp = os.environ.get("RUNNER_TEMP", "")
    if not runner_temp:
        raise ValidationFailure("RUNNER_TEMP is required.")
    return Path(runner_temp)


def activate(options: argparse.Namespace) -> int:
    """Activate the Unity license once, so that editors which run at the same time use one activation."""
    folder = require_editor(options) / f"dxaudio-activation-{options.unity_version}"
    if folder.exists():
        shutil.rmtree(folder)
    folder.mkdir(parents=True)
    # The log can hold account details, so it stays in this folder, which no step uploads.
    log_path = folder / "activation.log"
    unity_args = ["-quit", "-batchmode", "-nographics", "-logFile", str(log_path)]
    command = editor_command(Path(options.unity_editor_path), [*unity_args, *credential_args()])
    observation = invoke_with_retry(
        command,
        dict(os.environ),
        log_path,
        folder / "no-results.xml",
        ACTIVATION_SECONDS,
        float(options.activation_retry_budget_seconds),
        0,
        0,
        False,
    )
    if observation.origin != "process-exit" or observation.exit_code != 0:
        write_redacted_tail(log_path)
        raise ValidationFailure(
            f"Unity could not activate its license (exit code {observation.exit_code})."
        )
    print("Activated the Unity license.", flush=True)
    return 0


@dataclass
class Worker:
    """One `run` of the concurrent command."""

    label: str
    arguments: list[str]
    log_path: Path
    log_name: str = "editmode.log"
    process: subprocess.Popen[bytes] | None = None
    started: float = 0.0
    seconds: float = 0.0
    exit_code: int | None = None


def _start(worker: Worker, environment: dict[str, str]) -> None:
    script = Path(__file__).resolve()
    flags = 0
    if sys.platform == "win32":
        # A group and a hidden console of its own: the step's Ctrl-C and Ctrl-Break reach only
        # the controller, which then stops the run's whole tree.
        flags = subprocess.CREATE_NEW_PROCESS_GROUP | subprocess.CREATE_NO_WINDOW
    with worker.log_path.open("wb") as log:
        worker.process = subprocess.Popen(  # noqa: S603 - this script, with typed arguments.
            [sys.executable, str(script), "run", "--activated", *worker.arguments],
            stdout=log,
            stderr=subprocess.STDOUT,
            env=environment,
            creationflags=flags,
            start_new_session=sys.platform != "win32",
        )
    worker.started = time.monotonic()
    print(f"Started the {worker.label} run.", flush=True)


def _children(process: subprocess.Popen[bytes]) -> list[int]:
    """The process IDs of a run's children: its editor runs among them, in a session of its own."""
    with contextlib.suppress(OSError, subprocess.TimeoutExpired):
        listed = subprocess.run(  # noqa: S603 - fixed system command with a numeric process ID.
            ["pgrep", "-P", str(process.pid)],  # noqa: S607 - POSIX utility.
            capture_output=True,
            text=True,
            check=False,
            timeout=STOP_SECONDS,
        )
        return [int(word) for word in listed.stdout.split() if word.isdigit()]
    return []


def _ended(process: subprocess.Popen[bytes]) -> bool:
    try:
        process.wait(timeout=STOP_SECONDS)
    except subprocess.TimeoutExpired:
        return False
    return True


def _stop(worker: Worker) -> bool:
    """Stop a run and its editor, and say whether they stopped."""
    process = worker.process
    if process is None or process.poll() is not None:
        return True
    if sys.platform != "win32":
        # SIGINT lets the run's own cleanup stop its editor, which runs in a session of its own.
        with contextlib.suppress(ProcessLookupError):
            os.killpg(process.pid, signal.SIGINT)
        if _ended(process):
            return True
        # The run did not stop its editor, so stop the editor's session before the run.
        for child in _children(process):
            with contextlib.suppress(ProcessLookupError, PermissionError):
                group = os.getpgid(child)
                if group != os.getpgrp():
                    os.killpg(group, signal.SIGKILL)
    # On Windows this stops the whole tree, the editor included.
    _kill_tree(process)
    if _ended(process):
        # On POSIX, finding the editor's separate session was best effort.
        if sys.platform != "win32":
            print(
                f"::error::Forced the {worker.label} run to stop. Editor exit unknown.",
                flush=True,
            )
        return sys.platform == "win32"
    print(f"::error::Could not stop the {worker.label} run and its editor.", flush=True)
    return False


def _interrupt(_number: int, _frame: object) -> None:
    raise KeyboardInterrupt


def concurrent(options: argparse.Namespace) -> int:
    """Activate once, then run both EditMode states and, if asked, the WebGL build at once."""
    for stream in (sys.stdout, sys.stderr):
        if isinstance(stream, io.TextIOWrapper):
            # Unity logs can hold any character, and Windows prints in its ANSI code page.
            stream.reconfigure(encoding="utf-8", errors="replace")
    folder = require_editor(options) / f"dxaudio-concurrent-{options.unity_version}"
    if folder.exists():
        shutil.rmtree(folder)
    folder.mkdir(parents=True)
    integration = ["--dxmessaging-version", options.dxmessaging_version]
    if options.with_unity_helpers:
        integration.append("--with-unity-helpers")
    workers = [
        Worker("no-integration", ["--dxmessaging-version="], folder / "no-integration.log"),
        Worker("integration", integration, folder / "integration.log"),
    ]
    if options.webgl_build:
        webgl = ["--webgl-build", "--dxmessaging-version="]
        workers.append(Worker("webgl", webgl, folder / "webgl.log", "webgl.log"))
    for worker in workers:
        worker.arguments = ["--label", worker.label, *worker.arguments]
    # Only the activation uses the credentials, so the runs and their editors never get them.
    environment = {
        **{name: value for name, value in os.environ.items() if name not in CREDENTIALS},
        "UNITY_VERSION": options.unity_version,
        "UNITY_EDITOR_PATH": options.unity_editor_path,
        "DXAUDIO_CONCURRENT_WORKER": "1",
        "PYTHONIOENCODING": "utf-8",
    }
    # A cancelled step must not leave an editor running, the activation's included: the runs
    # and the editors have process groups of their own.
    handled = [signal.SIGINT, signal.SIGTERM]
    if sys.platform == "win32":
        handled.append(signal.SIGBREAK)
    previous = [(number, signal.getsignal(number)) for number in handled]
    for number in handled[1:]:
        signal.signal(number, _interrupt)
    try:
        activate(options)
        deadline = time.monotonic() + options.timeout_seconds
        for worker in workers:
            _start(worker, environment)
        while any(worker.exit_code is None for worker in workers):
            for worker in workers:
                if worker.exit_code is None and worker.process is not None:
                    code = worker.process.poll()
                    if code is not None:
                        worker.exit_code = code
                        worker.seconds = time.monotonic() - worker.started
                        print(
                            f"The {worker.label} run ended with exit code {code} after "
                            f"{worker.seconds:.0f} s.",
                            flush=True,
                        )
            if time.monotonic() >= deadline:
                # Only a late EditMode run fails the step; a late WebGL build fails only its lane.
                late = [worker for worker in workers if worker.exit_code is None]
                level = "error" if any(w.log_name == "editmode.log" for w in late) else "warning"
                print(
                    f"::{level}::The Unity runs did not end within {options.timeout_seconds} s.",
                    flush=True,
                )
                break
            time.sleep(0.25)
    finally:
        # A second signal must not cut the cleanup short.
        for number in handled:
            signal.signal(number, signal.SIG_IGN)
        stopped = [_stop(worker) for worker in workers]
        failed = _report(workers, options)
        for number, handler in previous:
            if handler is not None:
                signal.signal(number, handler)
    return 1 if failed or not all(stopped) else 0


def _report(workers: list[Worker], options: argparse.Namespace) -> int:
    """Print each run's output and, for a failed run, its log tail and failed tests."""
    failed = 0
    outputs = os.environ.get("GITHUB_OUTPUT", "")
    if outputs:
        # A later step can act on one run: it uploads a good WebGL build after an EditMode failure.
        with Path(outputs).open("a", encoding="utf-8") as stream:
            for worker in workers:
                outcome = "success" if worker.exit_code == 0 else "failure"
                stream.write(f"{worker.label}={outcome}\n")
    for worker in workers:
        if worker.process is None:
            continue
        text = worker.log_path.read_text(encoding="utf-8", errors="replace")
        print(f"::group::{worker.label} run output", flush=True)
        print(safe_report(text), end="" if text.endswith("\n") else "\n", flush=True)
        print("::endgroup::", flush=True)
        if worker.exit_code != 0:
            # The WebGL lane is optional: its build reports through the step output, not the exit code.
            failed += 1 if worker.log_name == "editmode.log" else 0
            ended = "did not end" if worker.exit_code is None else f"failed ({worker.exit_code})"
            lane = "EditMode" if worker.log_name == "editmode.log" else "WebGL build"
            level = "error" if lane == "EditMode" else "warning"
            print(f"::{level}::The {worker.label} {lane} run {ended}.", flush=True)
            report = argparse.Namespace(
                unity_version=options.unity_version,
                label=worker.label,
                log_name=worker.log_name,
                log_path="",
                results_path="",
            )
            tail(report)
    return failed


def tail(options: argparse.Namespace) -> int:
    """Print a redacted log tail and the failed NUnit cases for one run."""
    lane = "EditMode" if options.log_name == "editmode.log" else "WebGL build"
    log_path = Path(options.log_path) if options.log_path else Path()
    results_path = Path(options.results_path) if options.results_path else Path()
    runner_temp = os.environ.get("RUNNER_TEMP", "")
    run_label = ""
    if runner_temp and options.unity_version:
        run_label = run_name(options.unity_version, options.label)
        base = Path(runner_temp) / f"dxaudio-results-{run_label}"
        if not options.log_path:
            log_path = base / options.log_name
        if not options.results_path:
            results_path = base / "editmode-results.xml"
    print(f"Unity {lane} log tail (redacted):", flush=True)
    write_redacted_tail(log_path)
    if not results_path or not results_path.is_file():
        print(f"Unity {lane} failures: no result file.", flush=True)
        return 0
    print(f"Unity {lane} failures:", flush=True)
    try:
        root = parse_nunit_result(results_path)
        failed = write_failed_cases(root)
        print(f"  {failed} failed case(s).", flush=True)
        write_nunit_timings(root, run_label)
    except (ValidationFailure, ET.ParseError) as error:
        print(f"  | {safe_report(f'Could not read result: {error}')}", flush=True)
    return 0


def drive(options: argparse.Namespace) -> int:
    """Serve one built WebGL player and drive it in a headless browser."""
    if not options.build_dir:
        raise ValidationFailure("The WebGL drive needs --build-dir pointing at the built player.")
    for name, value in (
        ("port", int(options.port)),
        ("cdp_port", int(options.cdp_port)),
    ):
        if not 0 <= value <= 65535:
            raise ValidationFailure(f"The WebGL drive needs {name} in 0..65535; got {value}.")
    timeout_seconds = float(options.timeout_seconds)
    if timeout_seconds <= 0.0:
        raise ValidationFailure("The WebGL drive needs a positive --timeout-seconds.")
    live_seconds = float(options.live_seconds)
    if live_seconds <= 0.0:
        raise ValidationFailure("The WebGL drive needs a positive --live-seconds.")
    hide_seconds = float(options.hide_seconds)
    if hide_seconds < 0.0:
        raise ValidationFailure("The WebGL drive needs a non-negative --hide-seconds.")
    report_dir = options.report_dir or str(Path(options.build_dir).parent / "webgl-drive")
    try:
        return webgl_drive.run_drive(
            webgl_drive.DriveOptions(
                build_dir=Path(options.build_dir),
                report_dir=Path(report_dir),
                browser=str(options.browser),
                port=int(options.port),
                cdp_port=int(options.cdp_port),
                timeout_seconds=timeout_seconds,
                live_seconds=live_seconds,
                hide_seconds=hide_seconds,
                redact=safe_report,
                engine=str(options.engine),
                worklet=options.worklet == "on",
            )
        )
    except webgl_engines.DriveFailure as error:
        raise ValidationFailure(safe_report(str(error))) from error


def listen(options: argparse.Namespace) -> int:
    """Render the Web Audio bridge and play the worklet in one browser, without a build."""
    try:
        return webgl_drive.run_listen(
            str(options.engine), Path(options.report_dir), float(options.live_seconds)
        )
    except webgl_engines.DriveFailure as error:
        raise ValidationFailure(safe_report(str(error))) from error


def build_parser() -> argparse.ArgumentParser:
    parser = argparse.ArgumentParser(
        prog="unity-validation",
        description="Run or report one disposable Unity EditMode validation.",
    )
    subparsers = parser.add_subparsers(dest="command", required=True)
    run_parser = subparsers.add_parser("run", help="create a disposable project and run Unity")
    run_parser.add_argument("--unity-version", default=os.environ.get("UNITY_VERSION", ""))
    run_parser.add_argument("--unity-editor-path", default=os.environ.get("UNITY_EDITOR_PATH", ""))
    run_parser.add_argument("--package-root", default=os.environ.get("GITHUB_WORKSPACE", ""))
    run_parser.add_argument(
        "--dxmessaging-version", default=os.environ.get("DXMESSAGING_VERSION", "")
    )
    run_parser.add_argument("--with-unity-helpers", action="store_true")
    run_parser.add_argument("--label", default=os.environ.get("UNITY_TEST_LABEL", ""))
    run_parser.add_argument(
        "--consumer-archive", default=os.environ.get("DXAUDIO_CONSUMER_ARCHIVE", "")
    )
    run_parser.add_argument("--archive-smoke", action="store_true")
    run_parser.add_argument("--integration-player-smoke", action="store_true")
    run_parser.add_argument("--unity-import-archive", default="")
    run_parser.add_argument("--webgl-build", action="store_true")
    run_parser.add_argument("--il2cpp-allocations", action="store_true")
    run_parser.add_argument("--android-build", action="store_true")
    run_parser.add_argument(
        "--activated",
        action="store_true",
        help="use the license that `activate` made active, and pass Unity no credentials",
    )
    run_parser.add_argument("--graph-canvas-capture", action="store_true")
    run_parser.add_argument("--editor-timeout-seconds", type=int, default=2400)
    run_parser.add_argument("--editor-stall-seconds", type=int, default=300)
    run_parser.add_argument("--completion-grace-seconds", type=int, default=120)
    run_parser.add_argument("--activation-retry-budget-seconds", type=int, default=360)
    run_parser.set_defaults(handler=run)
    activate_parser = subparsers.add_parser("activate", help="activate the Unity license once")
    concurrent_parser = subparsers.add_parser(
        "concurrent",
        help="activate once, then run EditMode with and without the integration at the same time",
    )
    for parser_of_editor in (activate_parser, concurrent_parser):
        parser_of_editor.add_argument(
            "--unity-version", default=os.environ.get("UNITY_VERSION", "")
        )
        parser_of_editor.add_argument(
            "--unity-editor-path", default=os.environ.get("UNITY_EDITOR_PATH", "")
        )
        parser_of_editor.add_argument("--activation-retry-budget-seconds", type=int, default=360)
    activate_parser.set_defaults(handler=activate)
    concurrent_parser.add_argument("--dxmessaging-version", required=True)
    concurrent_parser.add_argument("--with-unity-helpers", action="store_true")
    concurrent_parser.add_argument("--webgl-build", action="store_true")
    concurrent_parser.add_argument("--timeout-seconds", type=float, default=CONCURRENT_SECONDS)
    concurrent_parser.set_defaults(handler=concurrent)
    tail_parser = subparsers.add_parser("tail", help="print a redacted log tail")
    tail_parser.add_argument("--unity-version", default=os.environ.get("UNITY_VERSION", ""))
    tail_parser.add_argument("--label", default=os.environ.get("UNITY_TEST_LABEL", ""))
    tail_parser.add_argument("--log-name", default="editmode.log")
    tail_parser.add_argument("--log-path", default="")
    tail_parser.add_argument("--results-path", default="")
    tail_parser.set_defaults(handler=tail)
    drive_parser = subparsers.add_parser(
        "drive",
        help="serve a built WebGL player and drive it in a headless browser",
    )
    drive_parser.add_argument("--build-dir", default=os.environ.get("DXAUDIO_WEBGL_BUILD_DIR", ""))
    drive_parser.add_argument(
        "--report-dir", default=os.environ.get("DXAUDIO_WEBGL_REPORT_DIR", "")
    )
    drive_parser.add_argument("--browser", default=os.environ.get("DXAUDIO_WEB_BROWSER", ""))
    drive_parser.add_argument("--port", type=int, default=0)
    drive_parser.add_argument("--cdp-port", type=int, default=0)
    drive_parser.add_argument("--timeout-seconds", type=int, default=120)
    drive_parser.add_argument("--live-seconds", type=float, default=3.0)
    drive_parser.add_argument("--hide-seconds", type=float, default=30.0)
    drive_parser.add_argument("--engine", choices=webgl_engines.ENGINES, default="chromium")
    drive_parser.add_argument("--worklet", choices=("on", "off"), default="on")
    drive_parser.set_defaults(handler=drive)
    listen_parser = subparsers.add_parser(
        "listen",
        help="render the Web Audio bridge and play the worklet in one browser, without a build",
    )
    listen_parser.add_argument("--engine", choices=webgl_engines.ENGINES, required=True)
    listen_parser.add_argument("--report-dir", required=True)
    listen_parser.add_argument("--live-seconds", type=float, default=3.0)
    listen_parser.set_defaults(handler=listen)
    compare_parser = subparsers.add_parser(
        "compare-graph-canvas",
        help="validate Studio and Mix Monitor captures and compare graph repaint times",
    )
    compare_parser.add_argument("--before", required=True)
    compare_parser.add_argument("--after", required=True)
    compare_parser.set_defaults(handler=compare_graph_canvas)
    manual_parser = subparsers.add_parser(
        "check-manual-captures",
        help="verify the manual's screenshots and editor sources",
    )
    manual_parser.add_argument("--package-root", default=TOOLING_ROOT)
    manual_parser.set_defaults(handler=check_manual_captures)
    return parser


def main(argv: Sequence[str] | None = None) -> int:
    options = build_parser().parse_args(argv)
    handler = cast("Callable[[argparse.Namespace], int]", options.handler)
    try:
        return int(handler(options))
    except ValidationFailure as error:
        print(safe_report(str(error)), file=sys.stderr, flush=True)
        return 1
    except KeyboardInterrupt:
        print("Unity validation interrupted.", file=sys.stderr, flush=True)
        return 130
    except Exception as error:  # a validator must fail closed and redact its cause
        print(safe_report(str(error)), file=sys.stderr, flush=True)
        return 1


if __name__ == "__main__":
    sys.exit(main())
