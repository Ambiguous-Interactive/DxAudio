#!/usr/bin/env python3
# /// script
# requires-python = ">=3.11"
# dependencies = []
# ///
"""Serve a built WebGL smoke player and drive it in a headless browser.

This is the second half of the WebGL lane (PLAN.md W-CI, spec map 01, items 2
to 6). ``--webgl-build`` produces the player; this module serves that build
over a plain static file server, injects ``webgl_shim.js`` into a served copy,
opens the page in headless Chromium with the autoplay restriction lifted, and
reads ``window.__audioReport`` over the Chrome DevTools protocol.

The first run is the lane's red measurement on today's code: Unity does not
run ``OnAudioFilterRead`` on Web, so the cue shaped through a DSP chain and
graph must measure at exactly the level ratio of its dry counterpart (half,
because the smoke player authors the shaped clip at half amplitude). A ratio
outside the inert band means the chains actually ran, which contradicts the
recorded platform facts and fails the lane until the record is updated.

A live voice renders on the browser's audio thread. ``--worklet off`` takes the
worklet's files away, so that it renders on the main thread as on a page without
``https``. ``--engine firefox`` and ``--engine webkit`` drive only the live voice:
it must stay silent before the first click and start with it.

``listen`` needs no build. It renders the bridge and plays the worklet in an empty
page of one browser.

Examples::

    uv run --no-project scripts/unity/unity_validation.py drive \\
        --build-dir "$RUNNER_TEMP/dxaudio-results-6000.5.2f1-webgl/webgl-build"
    uv run --no-project --with playwright==1.66.1 \\
        scripts/unity/unity_validation.py listen --engine webkit \\
        --report-dir "$RUNNER_TEMP/webgl-listen"
"""

from __future__ import annotations

import base64
import contextlib
import gzip
import hashlib
import http.client
import http.server
import json
import os
import shutil
import socket
import struct
import subprocess
import sys
import threading
import time
import urllib.parse
import urllib.request
from dataclasses import dataclass
from functools import partial
from math import isfinite, sqrt
from pathlib import Path
from typing import TYPE_CHECKING, cast

from webgl_engines import DriveFailure, EnginePage

if TYPE_CHECKING:
    from collections.abc import Callable, Generator, Mapping, Sequence

    from webgl_engines import BrowserState, PageConnection

SHIM_SCRIPT_TAG = '<script src="shim.js"></script>'
SHIM_NAME = "webgl_shim.js"
BRIDGE_RENDER_NAME = "webgl_bridge_render.js"
BRIDGE_SOURCE = Path("Runtime/Platforms/WebGL/Plugins/WebGL/DxAudioWebBridge.jslib")
WORKLET_PAGE_NAME = "webgl_worklet_page.js"
WORKLET_SOURCE = Path("Runtime/Platforms/WebGL/Worklet")
# Where the build step puts the worklet's files in a player.
WORKLET_FOLDER = Path("StreamingAssets/DxAudio")
# An empty page with shared memory, which Firefox needs to hold the audio thread. A player gets none, as on most servers.
BRIDGE_PAGE_NAME = "bridge.html"
SMOKE_MARKER = "dxaudio-web-smoke"
REPORT_EXPRESSION = "JSON.stringify(window.__audioReport)"
DONE_PROBE_EXPRESSION = (
    "(() => { const r = window.__audioReport; return Boolean(r) && r.done === true; })()"
)
READY_PROBE_EXPRESSION = "document.readyState"
LINUX_BROWSER_NAMES: tuple[str, ...] = (
    "google-chrome",
    "google-chrome-stable",
    "chromium",
    "chromium-browser",
    "chrome",
    "microsoft-edge",
    "msedge",
)
# Each entry is an environment variable plus the application-relative path to
# one Chromium-family executable the named variable's installation root owns.
WINDOWS_BROWSER_PATHS: tuple[tuple[str, str], ...] = (
    ("ProgramFiles", "Google/Chrome/Application/chrome.exe"),
    ("ProgramFiles(x86)", "Google/Chrome/Application/chrome.exe"),
    ("LocalAppData", "Google/Chrome/Application/chrome.exe"),
    ("ProgramFiles", "Microsoft/Edge/Application/msedge.exe"),
    ("ProgramFiles(x86)", "Microsoft/Edge/Application/msedge.exe"),
)
MAC_BROWSER_PATHS: tuple[str, ...] = (
    "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome",
    "/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge",
    "/Applications/Chromium.app/Contents/MacOS/Chromium",
)
WEBSOCKET_GUID = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11"
# The smoke player authors the shaped clip at half amplitude, so an inert Web
# output measures a shaped-to-dry level ratio of exactly one half. The band is
# wide against that target and still two to four times away from any DSP run:
# the bit-crusher plus drive-20 distortion raises the level far past the band.
EXPECTED_RATIO = 0.5
INERT_BAND = (0.35, 0.65)
SILENT_RMS = 0.01
# The synthetic clip Web plays must match the player's one-pass render in length
# and level. Float samples match exactly; the band only allows for resampling. A
# clip that Web fills wrongly moves either by more: the smallest case, a lost
# final 1,884 of 26,460 frames, moves the level by 3.6%.
SYNTHETIC_CLIP_TOLERANCE = 0.01
SHAPED_SILENCE_DIVISOR = 20.0
LIVE_MINIMUM_CHUNKS = 10
# LiveGraphState.Ready
LIVE_GRAPH_READY = 2
LIVE_MAX_LEAD_MS = 150.0
LIVE_MAX_PARAM_LATENCY_MS = 33.4
LIVE_MAX_P95_CPU_MS = 4.0
LIVE_PARAM_STEP_RATIO = 1.5
VISIBILITY_MAX_RESUME_MS = 200.0
BRIDGE_MAX_CLICK_DBFS = -40.0
BRIDGE_MAX_HIDDEN_RMS = 0.001
# WebKit's own message path to its audio thread took up to 43 ms, in steps of 10.7 ms.
WEBKIT_MAX_PARAM_LATENCY_MS = 60.0
# The stall is 250 ms long. A player at 60 fps has no frame of this length by itself.
LIVE_MINIMUM_STALL_MS = 250.0
FIRST_CLICK_SECONDS = 5.0
WAITING_FOR_CLICK_LOG = '"event":"phase","name":"live"'
VISIBILITY_READY_PROBE_EXPRESSION = (
    "(() => { const r = window.__audioReport; const v = r && r.visibility; "
    "return Boolean(v && v.ready === true && v.triggered !== true); })()"
)
MAX_FRAME_BYTES = 64 * 1024 * 1024


def _identity(text: str) -> str:
    return text


@dataclass(frozen=True)
class DriveOptions:
    """Where the build lives, where the evidence goes, and which browser runs."""

    build_dir: Path
    report_dir: Path
    browser: str = ""
    port: int = 0
    cdp_port: int = 0
    timeout_seconds: float = 120.0
    live_seconds: float = 3.0
    hide_seconds: float = 30.0
    redact: Callable[[str], str] = _identity
    engine: str = "chromium"
    worklet: bool = True


@dataclass(frozen=True)
class AudioEvent:
    """One observed output-audio block or scheduled start."""

    kind: str
    rms: float
    duration: float
    when: float


@dataclass(frozen=True)
class Measurement:
    """The dry-versus-shaped level comparison the lane's red test reads."""

    dry_rms: float
    shaped_rms: float
    ratio: float
    dry_events: int
    shaped_events: int


@dataclass(frozen=True)
class Finding:
    """One verdict line; ``fail`` rejects the run, the rest record evidence."""

    severity: str
    message: str


def _fail(message: str) -> Finding:
    return Finding("fail", message)


def _warning(message: str) -> Finding:
    return Finding("warning", message)


def _note(message: str) -> Finding:
    return Finding("note", message)


def _as_mapping(value: object) -> dict[str, object] | None:
    """Narrow one decoded JSON value to a string-keyed mapping, else None."""
    return cast("dict[str, object]", value) if isinstance(value, dict) else None


def _as_list(value: object) -> list[object] | None:
    """Narrow one decoded JSON value to a list, else None."""
    return cast("list[object]", value) if isinstance(value, list) else None


def _optional_finite_float(value: object) -> float | None:
    if isinstance(value, bool) or not isinstance(value, (int, float)):
        return None
    number = float(value)
    return number if isfinite(number) else None


def _coerce_float(value: object) -> float:
    parsed = _optional_finite_float(value)
    return parsed if parsed is not None else 0.0


def _coerce_int(value: object) -> int:
    if isinstance(value, bool) or not isinstance(value, int):
        return 0
    return int(value)


def _child_mapping(report: Mapping[str, object], key: str) -> dict[str, object]:
    child = _as_mapping(report.get(key))
    return child if child is not None else {}


def _played_flags(report: Mapping[str, object]) -> tuple[bool, bool]:
    played = _child_mapping(report, "played")
    return played.get("dry") is True, played.get("shaped") is True


def _audio_events(report: Mapping[str, object], phase: str = "inert") -> list[AudioEvent]:
    """Collect output-audio observations for one phase, skipping input-side buffers."""
    events = _as_list(report.get("events"))
    if events is None:
        return []
    result: list[AudioEvent] = []
    for entry in events:
        block = _as_mapping(entry)
        if block is None:
            continue
        kind = block.get("kind")
        if kind not in ("start", "process"):
            continue
        entry_phase = block.get("phase")
        if isinstance(entry_phase, str) and entry_phase != phase:
            continue
        if block.get("canceled") is True:
            continue
        result.append(
            AudioEvent(
                kind=str(kind),
                rms=_coerce_float(block.get("rms")),
                duration=_coerce_float(block.get("duration")),
                when=_coerce_float(block.get("when")),
            )
        )
    return result


def _largest_gap_split(whens: Sequence[float]) -> int | None:
    """Return the split index after the largest gap between consecutive times."""
    if len(whens) < 2:
        return None
    best_index = None
    best_gap = 0.0
    for index in range(1, len(whens)):
        gap = whens[index] - whens[index - 1]
        if gap > best_gap:
            best_gap = gap
            best_index = index
    if best_index is None or best_gap <= 0.0:
        return None
    return best_index


def measure_inertness(events: Sequence[AudioEvent]) -> Measurement | None:
    """Compare the shaped and dry output levels by energy-weighted RMS.

    The cues play in sequence, so the window split follows the largest gap
    between scheduled times, or the observation halves when the times carry no
    gaps. The split runs BEFORE any level filtering, so a silent shaped window
    stays a window and reads as silent instead of vanishing into the other
    side. Inside a window, exact-zero blocks are skipped (gap silence carries
    no energy) and the window level is the energy-weighted RMS of the rest;
    short fade chunks carry little energy and barely move it.
    """
    ordered = [event for event in events if event.duration > 0.0]
    if len(ordered) < 2:
        return None
    split = _largest_gap_split([event.when for event in ordered])
    if split is None:
        split = len(ordered) // 2
    dry = ordered[:split]
    shaped = ordered[split:]
    if not dry or not shaped:
        return None
    dry_rms = _window_rms(dry)
    shaped_rms = _window_rms(shaped)
    if dry_rms <= 0.0:
        return None
    return Measurement(
        dry_rms=dry_rms,
        shaped_rms=shaped_rms,
        ratio=shaped_rms / dry_rms,
        dry_events=len(dry),
        shaped_events=len(shaped),
    )


def _window_rms(window: Sequence[AudioEvent]) -> float:
    """Return the energy-weighted RMS of one window's non-silent blocks."""
    energy = 0.0
    time = 0.0
    for event in window:
        if event.rms <= 0.0:
            continue
        energy += event.rms * event.rms * event.duration
        time += event.duration
    if time <= 0.0:
        return 0.0
    return sqrt(energy / time)


def _surface_inventory(report: Mapping[str, object]) -> int:
    """Count the Web Audio surfaces the shim saw, without output measurement."""
    contexts = _as_list(report.get("contexts"))
    return (
        (len(contexts) if contexts is not None else 0)
        + _coerce_int(report.get("worklets"))
        + _coerce_int(report.get("processors"))
    )


def _live_timing(live: Mapping[str, object]) -> tuple[int, float | None]:
    """Use the higher observation from the browser and bridge in both reports."""
    underruns = max(_coerce_int(live.get("underruns")), _coerce_int(live.get("reportedUnderruns")))
    shim = _optional_finite_float(live.get("maxLeadMs"))
    bridge = _optional_finite_float(live.get("reportedLeadMs"))
    if shim is None or bridge is None or shim < 0.0 or bridge < 0.0:
        return underruns, None
    return underruns, max(shim, bridge)


def evaluate_live_report(live: Mapping[str, object], minimum_seconds: float = 0.0) -> list[Finding]:
    """Judge the live-control metrics against the gap, lead, latency, and CPU budgets."""
    findings: list[Finding] = []
    option = str(live.get("option") or "?")
    if live.get("ok") is not True:
        findings.append(_fail(f"the WebGL live stream (option {option}) did not report ok:true"))
    duration = _optional_finite_float(live.get("durationSeconds"))
    if minimum_seconds > 0.0 and (duration is None or duration < minimum_seconds):
        findings.append(
            _fail(
                f"the WebGL live stream ran for {duration if duration is not None else -1.0:.1f} s; "
                f"this drive asked for {minimum_seconds:.1f} s"
            )
        )
    started = _coerce_int(live.get("started"))
    if started < LIVE_MINIMUM_CHUNKS:
        findings.append(
            _fail(
                f"the WebGL live stream produced only {started} active chunk(s); "
                f"expected at least {LIVE_MINIMUM_CHUNKS}"
            )
        )
    peak_rms = _optional_finite_float(live.get("peakRms"))
    if peak_rms is None or peak_rms < SILENT_RMS:
        findings.append(
            _fail(
                f"the WebGL live output measured silent "
                f"(peak RMS {peak_rms if peak_rms is not None else -1.0:.4f} under {SILENT_RMS})"
            )
        )
    underruns, max_lead_ms = _live_timing(live)
    if underruns > 0:
        findings.append(_fail(f"the WebGL live stream recorded {underruns} underrun(s)"))
    gaps = _coerce_int(live.get("gaps"))
    overlaps = _coerce_int(live.get("overlaps"))
    max_gap_ms = _coerce_float(live.get("maxGapMs"))
    if gaps > 0 or overlaps > 0:
        findings.append(
            _fail(
                f"the WebGL live stream recorded {gaps} audio gap(s) and {overlaps} overlap(s) "
                f"(max gap {max_gap_ms:.2f} ms)"
            )
        )
    if max_lead_ms is None:
        findings.append(_fail("the WebGL live stream omitted a finite lead measurement"))
    elif max_lead_ms <= 0.0 or max_lead_ms > LIVE_MAX_LEAD_MS:
        findings.append(
            _fail(
                f"the WebGL live stream lead ({max_lead_ms:.1f} ms) is outside "
                f"(0, {LIVE_MAX_LEAD_MS:.0f}] ms"
            )
        )
    param_latency_ms = _optional_finite_float(live.get("paramLatencyMs"))
    pre_rms = _optional_finite_float(live.get("preChangeRms"))
    post_rms = _optional_finite_float(live.get("postChangeRms"))
    if (
        param_latency_ms is None
        or pre_rms is None
        or post_rms is None
        or param_latency_ms < 0.0
        or param_latency_ms > LIVE_MAX_PARAM_LATENCY_MS
        or pre_rms < SILENT_RMS
        or post_rms < pre_rms * LIVE_PARAM_STEP_RATIO
        or post_rms < SILENT_RMS
    ):
        findings.append(
            _fail(
                "the WebGL live parameter change failed the two-frame contract "
                f"(latency {param_latency_ms if param_latency_ms is not None else -1.0:.2f} ms, "
                f"budget {LIVE_MAX_PARAM_LATENCY_MS:.1f} ms, "
                f"RMS {pre_rms if pre_rms is not None else -1.0:.4f} -> "
                f"{post_rms if post_rms is not None else -1.0:.4f})"
            )
        )
    p95_cpu_ms = _optional_finite_float(live.get("p95CpuMs"))
    if p95_cpu_ms is None or p95_cpu_ms < 0.0 or p95_cpu_ms > LIVE_MAX_P95_CPU_MS:
        findings.append(
            _fail(
                "the WebGL live pump p95 CPU "
                f"({p95_cpu_ms if p95_cpu_ms is not None else -1.0:.2f} ms) failed the "
                f"[0, {LIVE_MAX_P95_CPU_MS:.1f}] ms frame budget"
            )
        )
    if (
        not findings
        and max_lead_ms is not None
        and param_latency_ms is not None
        and pre_rms is not None
        and post_rms is not None
        and p95_cpu_ms is not None
    ):
        findings.append(
            _note(
                f"WebGL live control (option {option}) passed: "
                f"{duration if duration is not None else 0.0:.1f} s, {started} active chunk(s), "
                f"0 underruns, 0 gaps, max lead {max_lead_ms:.1f} ms, "
                f"param latency {param_latency_ms:.2f} ms (RMS {pre_rms:.4f} -> {post_rms:.4f}), "
                f"p95 CPU {p95_cpu_ms:.2f} ms"
            )
        )
    return findings


def _limit(
    findings: list[Finding], label: str, value: float | None, maximum: float, unit: str
) -> None:
    if value is None or value < 0.0 or maximum < value:
        findings.append(
            _fail(f"{label}: {value if value is not None else -1.0:.2f} {unit}, limit {maximum:g}")
        )


def _silence_reason(report: Mapping[str, object]) -> str:
    """Say why a page gave no sound, as far as the report tells."""
    contexts = [_as_mapping(item) or {} for item in _as_list(report.get("contexts")) or []]
    if any(context.get("state") == "suspended" for context in contexts):
        return "its audio context never ran. Does this computer have a sound device?"
    output = _as_mapping(report.get("output")) or {}
    return str(output.get("error") or "no reason known")


def evaluate_audio_thread_report(
    report: Mapping[str, object], minimum_seconds: float = 0.0, engine: str = "chromium"
) -> list[Finding]:
    """Judge a voice on the audio thread from the samples that the bridge sent to the speakers."""
    findings: list[Finding] = []
    live = _child_mapping(report, "live")
    output = _as_mapping(report.get("output")) or {}
    if live.get("ok") is not True:
        findings.append(_fail("the WebGL live voice did not report ok:true"))
    duration = _optional_finite_float(live.get("durationSeconds")) or 0.0
    if duration < minimum_seconds:
        findings.append(
            _fail(f"the live voice ran for {duration:.1f} s, asked for {minimum_seconds:.1f} s")
        )
    blocks = _coerce_int(output.get("liveBlocks"))
    if blocks < LIVE_MINIMUM_CHUNKS:
        findings.append(_fail(f"the shim heard only {blocks} block(s): {_silence_reason(report)}"))
    silent = _coerce_int(output.get("silentLiveBlocks"))
    underruns = _coerce_int(live.get("reportedUnderruns"))
    if silent > 0 or underruns > 0:
        findings.append(
            _fail(f"the live voice had {underruns} gap(s) and {silent} silent block(s)")
        )
    stall = _optional_finite_float(live.get("stallMs"))
    if stall is None or stall < LIVE_MINIMUM_STALL_MS:
        findings.append(_fail(f"the page stood still for only {stall or 0.0:.0f} ms"))
    change = _optional_finite_float(output.get("changeMs"))
    change_limit = WEBKIT_MAX_PARAM_LATENCY_MS if engine == "webkit" else LIVE_MAX_PARAM_LATENCY_MS
    _limit(findings, "the time until a change sounds", change, change_limit, "ms")
    cpu = _optional_finite_float(live.get("p95CpuMs"))
    _limit(findings, "the main thread's p95 per frame", cpu, LIVE_MAX_P95_CPU_MS, "ms")
    step = _optional_finite_float(output.get("liveStepDbfs"))
    if step is None or step > BRIDGE_MAX_CLICK_DBFS:
        findings.append(
            _fail(f"the live voice clicked: {step if step is not None else 0.0:.1f} dBFS")
        )
    if not findings and change is not None and cpu is not None and step is not None:
        findings.append(
            _note(
                f"WebGL live voice on the audio thread ({engine}) passed: {duration:.1f} s, "
                f"{blocks} block(s), 0 gaps, page stall {stall or 0.0:.0f} ms, a change sounds after "
                f"{change:.1f} ms, loudest step {step:.1f} dBFS, p95 CPU {cpu:.2f} ms"
            )
        )
    return findings


def evaluate_heard_visibility(report: Mapping[str, object]) -> list[Finding]:
    """Judge a hide and a show of a voice on the audio thread by its sound."""
    findings: list[Finding] = []
    visibility = _child_mapping(report, "visibility")
    output = _as_mapping(report.get("output")) or {}
    if visibility.get("ok") is not True:
        findings.append(_fail("the WebGL live visibility phase did not report ok:true"))
    hidden_blocks = _coerce_int(output.get("hiddenBlocks"))
    if hidden_blocks == 0:
        findings.append(_fail("the shim heard no block while the page was hidden"))
    hidden = _optional_finite_float(output.get("hiddenLevel"))
    _limit(findings, "the level while hidden", hidden, BRIDGE_MAX_HIDDEN_RMS, "RMS")
    resume = _optional_finite_float(output.get("resumeMs"))
    _limit(findings, "the time until a shown page sounds", resume, VISIBILITY_MAX_RESUME_MS, "ms")
    if _coerce_float(output.get("shownLevel")) < SILENT_RMS:
        findings.append(_fail("the live voice was silent after the page showed again"))
    step = _optional_finite_float(output.get("visibilityStepDbfs"))
    if step is None or step > BRIDGE_MAX_CLICK_DBFS:
        findings.append(
            _fail(f"the hide or the show clicked: {step if step is not None else 0.0:.1f} dBFS")
        )
    gaps = _coerce_int(visibility.get("underrunsDelta"))
    if gaps > 0:
        findings.append(_fail(f"the WebGL tab hide/show transition recorded {gaps} underrun(s)"))
    if not findings and resume is not None and step is not None:
        findings.append(
            _note(
                f"WebGL tab hide/show passed: silent for {hidden_blocks} hidden block(s), sounds "
                f"{resume:.1f} ms after the show, loudest step {step:.1f} dBFS, 0 underruns "
                f"(mode {visibility.get('mode') or 'unknown'})"
            )
        )
    return findings


def evaluate_lost_focus(report: Mapping[str, object]) -> list[Finding]:
    """Judge a voice on the audio thread while the player has no focus and so no frames."""
    findings: list[Finding] = []
    focus = _as_mapping(report.get("focus"))
    if focus is None:
        return [_fail("the WebGL smoke player never entered the focus phase")]
    if focus.get("ok") is not True:
        findings.append(_fail("the player went on without the focus"))
    silent = _optional_finite_float(focus.get("silentBlocks"))
    _limit(findings, "the silence when only the canvas lost the focus", silent, 0.0, "blocks")
    if _coerce_int(focus.get("waitingBlocks")) == 0:
        findings.append(_fail("the shim heard no block while the page had no focus"))
    waiting = _optional_finite_float(focus.get("waitingLevel"))
    _limit(findings, "the level without the focus", waiting, BRIDGE_MAX_HIDDEN_RMS, "RMS")
    if _coerce_float(focus.get("foundLevel")) < SILENT_RMS:
        findings.append(_fail("the live voice was silent after the focus came back"))
    step = _optional_finite_float(focus.get("stepDbfs"))
    if step is None or step > BRIDGE_MAX_CLICK_DBFS:
        findings.append(
            _fail(f"the focus change clicked: {step if step is not None else 0.0:.1f} dBFS")
        )
    gaps = _optional_finite_float(focus.get("underruns"))
    _limit(findings, "the underruns of a focus change", gaps, 0.0, "underruns")
    if not findings and step is not None:
        findings.append(
            _note(
                "WebGL lost focus passed: the voice waits without the focus and goes on with it, "
                f"loudest step {step:.1f} dBFS, 0 underruns"
            )
        )
    return findings


def evaluate_first_click(report: Mapping[str, object]) -> list[Finding]:
    """Judge a page that may make no sound before its first click."""
    click = _as_mapping(_child_mapping(report, "live").get("click")) or {}
    sound = _optional_finite_float(
        (_as_mapping(report.get("output")) or {}).get("firstSoundAfterClickMs")
    )
    findings: list[Finding] = []
    if click.get("state") == "running" or not click:
        findings.append(_fail(f"the sound did not wait for the first click: {dict(click)}"))
    _limit(
        findings,
        "the time from the first click to the sound",
        sound,
        FIRST_CLICK_SECONDS * 1e3,
        "ms",
    )
    if not findings:
        findings.append(
            _note(f"the first click started the live voice after {sound or 0.0:.0f} ms")
        )
    return findings


def evaluate_visibility_report(visibility: Mapping[str, object]) -> list[Finding]:
    """Judge the player's stale audio, hidden pushes, resume latency and level after a hide."""
    findings: list[Finding] = []
    if visibility.get("ok") is not True:
        findings.append(_fail("the WebGL live visibility phase did not report ok:true"))
    hide_count = _coerce_int(visibility.get("hideCount"))
    show_count = _coerce_int(visibility.get("showCount"))
    if hide_count < 1 or show_count < 1:
        findings.append(
            _fail(
                f"the WebGL visibility phase did not observe both hide and show "
                f"(hideCount={hide_count}, showCount={show_count})"
            )
        )
    pre_after_show = _coerce_int(visibility.get("preHideAudioAfterShow"))
    if pre_after_show > 0:
        findings.append(
            _fail(
                f"the WebGL live voice played {pre_after_show} pre-hide source(s) after the tab "
                "became visible"
            )
        )
    pushed_hidden = _coerce_int(visibility.get("pushedWhileHidden"))
    if pushed_hidden > 0:
        findings.append(
            _fail(f"the WebGL live voice pushed {pushed_hidden} chunk(s) while the tab was hidden")
        )
    resume_ms = _optional_finite_float(visibility.get("resumeLatencyMs"))
    if resume_ms is None or resume_ms < 0.0 or resume_ms > VISIBILITY_MAX_RESUME_MS:
        findings.append(
            _fail(
                "the WebGL live voice resume latency "
                f"({resume_ms if resume_ms is not None else -1.0:.2f} ms) failed the "
                f"[0, {VISIBILITY_MAX_RESUME_MS:.0f}] ms budget"
            )
        )
    post_rms = _optional_finite_float(visibility.get("postShowRms"))
    if post_rms is None or post_rms < SILENT_RMS:
        findings.append(
            _fail(
                "the WebGL live voice measured silent after tab show "
                f"(RMS {post_rms if post_rms is not None else -1.0:.4f} under {SILENT_RMS})"
            )
        )
    underruns_delta = _coerce_int(visibility.get("underrunsDelta"))
    if underruns_delta > 0:
        findings.append(
            _fail(f"the WebGL tab hide/show transition recorded {underruns_delta} underrun(s)")
        )
    if not findings and resume_ms is not None and post_rms is not None:
        findings.append(
            _note(
                "WebGL tab hide/show passed: 0 pre-hide sources after show, 0 hidden pushes, "
                f"0 underruns, resume {resume_ms:.1f} ms (RMS {post_rms:.4f}) "
                f"(mode {visibility.get('mode') or 'unknown'})"
            )
        )
    return findings


def evaluate_bridge_render(cases: object) -> list[Finding]:
    """Judge the bridge's own output, which the browser rendered sample by sample."""
    findings: list[Finding] = []
    loudest = -120.0
    count = 0
    for entry in _as_list(cases) or []:
        case = _as_mapping(entry) or {}
        name = str(case.get("name") or "?")
        underruns = _coerce_int(case.get("underruns"))
        if underruns > 0:
            findings.append(_fail(f"the rendered bridge ({name}) had {underruns} underrun(s)"))
        silenced = 0
        for raw in _as_list(case.get("events")) or []:
            event = _as_mapping(raw) or {}
            label = f"{event.get('name') or '?'} at {_coerce_float(event.get('time')):.2f} s"
            step = _optional_finite_float(event.get("stepDbfs"))
            count += 1
            if step is None or step > BRIDGE_MAX_CLICK_DBFS:
                findings.append(
                    _fail(
                        f"the rendered bridge ({name}) clicked after {label}: "
                        f"{step if step is not None else 0.0:.1f} dBFS "
                        f"(limit {BRIDGE_MAX_CLICK_DBFS:.0f} dBFS)"
                    )
                )
            else:
                loudest = max(loudest, step)
            hidden = _optional_finite_float(event.get("hiddenRms"))
            if hidden is not None:
                silenced += 1
                if hidden > BRIDGE_MAX_HIDDEN_RMS:
                    findings.append(
                        _fail(f"the rendered bridge ({name}) still played after {label}")
                    )
        if silenced == 0:
            findings.append(_fail(f"the rendered bridge ({name}) measured no silence after a hide"))
        if _coerce_float(case.get("playingRms")) < SILENT_RMS:
            findings.append(_fail(f"the rendered bridge ({name}) was silent while it played"))
    if count == 0:
        findings.append(_fail("the browser did not render the Web Audio bridge"))
    if not findings:
        findings.append(
            _note(
                f"the rendered bridge passed: loudest step {loudest:.1f} dBFS after "
                f"{count} level, hide and show event(s)"
            )
        )
    return findings


def _evaluate_synthetic_clip(synthetic: Mapping[str, object]) -> list[Finding]:
    """Compare the synthetic clip buffer Web played with the player's render."""
    expected_rms = _optional_finite_float(synthetic.get("expectedRms"))
    expected_seconds = _optional_finite_float(synthetic.get("expectedSeconds"))
    if (
        expected_rms is None
        or expected_seconds is None
        or expected_rms < SILENT_RMS
        or expected_seconds <= 0.0
    ):
        return [
            _fail(
                "the WebGL smoke player did not report the synthetic clip's expected RMS and length"
            )
        ]
    clip_rms = _coerce_float(synthetic.get("clipRms"))
    clip_seconds = _coerce_float(synthetic.get("clipSeconds"))
    findings: list[Finding] = []
    if expected_seconds * SYNTHETIC_CLIP_TOLERANCE < abs(clip_seconds - expected_seconds):
        findings.append(
            _fail(
                f"the WebGL synthetic clip lasted {clip_seconds:.4f} s; "
                f"the player rendered {expected_seconds:.4f} s"
            )
        )
    if expected_rms * SYNTHETIC_CLIP_TOLERANCE < abs(clip_rms - expected_rms):
        findings.append(
            _fail(
                f"the WebGL synthetic clip measured RMS {clip_rms:.4f}; "
                f"the player rendered RMS {expected_rms:.4f}"
            )
        )
    return findings


def evaluate_synthetic_report(synthetic: Mapping[str, object]) -> list[Finding]:
    """Judge the R5 warmed synthetic cue phase on WebGL."""
    findings: list[Finding] = []
    if synthetic.get("played") is not True:
        findings.append(_fail("the WebGL synthetic cue did not report ok:true"))
    if synthetic.get("supportsPerBlockDsp") is not False:
        findings.append(
            _fail(
                "DxAudioAudioCapabilities.SupportsPerBlockDsp did not report false on WebGL "
                f"(got {synthetic.get('supportsPerBlockDsp')!r})"
            )
        )
    warm_clips = _coerce_int(synthetic.get("warmClips"))
    if warm_clips < 1:
        findings.append(
            _fail(f"the WebGL synthetic cue warmed {warm_clips} clip(s); expected at least 1")
        )
    peak_rms = _coerce_float(synthetic.get("peakRms"))
    if peak_rms < SILENT_RMS:
        findings.append(
            _fail(
                f"the WebGL synthetic cue measured silent "
                f"(peak RMS {peak_rms:.4f} under {SILENT_RMS})"
            )
        )
    findings.extend(_evaluate_synthetic_clip(synthetic))
    if not findings:
        findings.append(
            _note(
                f"WebGL synthetic cue passed: {warm_clips} warm clip(s), "
                f"peak RMS {peak_rms:.4f}, clip RMS {_coerce_float(synthetic.get('clipRms')):.4f} "
                f"over {_coerce_float(synthetic.get('clipSeconds')):.4f} s, SupportsPerBlockDsp=false"
            )
        )
    return findings


DRUM_FRAMES = 96_000
DRUM_BYTES = DRUM_FRAMES * 4
DRUM_BOUND = 2.0**-20


def _drum_samples(raw: bytes) -> tuple[float, ...]:
    if len(raw) != DRUM_BYTES:
        raise ValueError(f"expected {DRUM_BYTES} bytes, got {len(raw)}")
    values = struct.unpack(f"<{DRUM_FRAMES}f", raw)
    if not all(isfinite(value) for value in values):
        raise ValueError("non-finite sample")
    if sqrt(sum(value * value for value in values) / DRUM_FRAMES) < SILENT_RMS:
        raise ValueError("silent buffer")
    return values


def compare_drum_buffers(report: dict[str, object], build: Path) -> list[Finding]:
    """Check accepted browser starts against the build editor. Keep measurements instead of PCM."""
    drums = _child_mapping(report, "drums")
    findings: list[Finding] = []
    for preset in ("tight", "open"):
        try:
            with (build / f"{preset}.f32").open("rb") as stream:
                native = _drum_samples(stream.read(DRUM_BYTES + 1))
        except (OSError, ValueError) as error:
            findings.append(_fail(f"Invalid native {preset} drum reference: {error}"))
            native = ()
        for route in ("baked", "bridge"):
            key = f"{preset}-{route}"
            entry = _child_mapping(drums, key)
            encoded = entry.pop("pcm", None)
            if not native:
                continue
            if (
                _coerce_int(entry.get("starts")) != 1
                or _coerce_int(entry.get("channels")) != 1
                or _coerce_int(entry.get("rate")) != 48_000
            ):
                findings.append(_fail(f"{key} expected one mono start at 48000 Hz"))
                continue
            if not isinstance(encoded, str) or len(encoded) != 4 * (DRUM_BYTES // 3):
                findings.append(_fail(f"{key} expected {DRUM_FRAMES} samples"))
                continue
            try:
                played = _drum_samples(base64.b64decode(encoded, validate=True))
            except ValueError as error:
                findings.append(_fail(f"Invalid {key} samples: {error}"))
                continue
            maximum = 0.0
            index = 0
            for position, (actual, expected) in enumerate(zip(played, native, strict=True)):
                delta = abs(actual - expected)
                if delta > maximum:
                    maximum, index = delta, position
            entry.update(frames=len(played), maxDifference=maximum, worstIndex=index)
            verdict = _fail if maximum > DRUM_BOUND else _note
            findings.append(
                verdict(
                    f"{key}: {len(played)} samples, max difference {maximum:.9g} "
                    f"at sample {index}, bound {DRUM_BOUND:.9g}"
                )
            )
    return findings


def _evaluate_phases(
    report: Mapping[str, object], require_visibility: bool, live_seconds: float, engine: str
) -> list[Finding]:
    findings: list[Finding] = []
    on_audio_thread = False
    if "synthetic" in report:
        synthetic = _as_mapping(report.get("synthetic"))
        if synthetic is None:
            findings.append(
                _fail(
                    "the WebGL smoke player never entered the synthetic-cue phase "
                    "(synthetic is null)"
                )
            )
        else:
            findings.extend(evaluate_synthetic_report(synthetic))
    if "live" in report or live_seconds > 0.0:
        live = _as_mapping(report.get("live"))
        if live is None:
            findings.append(_fail("the WebGL smoke player never entered the live-control phase"))
        else:
            on_audio_thread = live.get("audioThread") is True
            findings.extend(
                evaluate_audio_thread_report(report, live_seconds, engine)
                if on_audio_thread
                else evaluate_live_report(live, live_seconds)
            )
    visibility = _as_mapping(report.get("visibility"))
    if visibility is not None:
        findings.extend(
            evaluate_heard_visibility(report)
            if on_audio_thread
            else evaluate_visibility_report(visibility)
        )
    elif require_visibility:
        findings.append(_fail("the WebGL smoke player never entered the visibility phase"))
    if on_audio_thread:
        findings.extend(evaluate_lost_focus(report))
    return findings


def evaluate_live_only(
    report: Mapping[str, object], *, require_visibility: bool, live_seconds: float, engine: str
) -> list[Finding]:
    """Judge a run that played only the live voice, in a browser that waits for a click."""
    findings: list[Finding] = []
    if report.get("done") is not True:
        findings.append(_fail("the smoke player did not reach its done marker"))
    phases = {key: report.get(key) for key in ("live", "output", "visibility", "focus", "contexts")}
    findings.extend(_evaluate_phases(phases, require_visibility, live_seconds, engine))
    findings.extend(evaluate_first_click(report))
    return findings


def evaluate_worklet_choice(report: Mapping[str, object], worklet: bool) -> list[Finding]:
    """A voice that falls back to the main thread still sounds, so only this shows it."""
    live = _as_mapping(report.get("live"))
    actual = None if live is None else live.get("audioThread")
    if live is None or actual is worklet:
        return []
    return [_fail(f"the voice should render on the audio thread: {worklet}, it did: {actual}")]


def evaluate_report(
    report: Mapping[str, object], *, require_visibility: bool = False, live_seconds: float = 0.0
) -> list[Finding]:
    """Judge one shim report against the lane's contract and record the red finding."""
    findings: list[Finding] = []
    dry_played, shaped_played = _played_flags(report)
    if report.get("done") is not True:
        findings.append(
            _fail("the shim never saw the smoke finish; the player did not reach its done marker")
        )
    if not dry_played or not shaped_played:
        findings.append(
            _fail(
                "the smoke player did not confirm both cues playing "
                f"(dry: {dry_played}, shaped: {shaped_played})"
            )
        )
    # A report with no measured output must still show each phase that the drive asked for.
    findings.extend(_evaluate_phases(report, require_visibility, live_seconds, "chromium"))
    events = _audio_events(report)
    if not events:
        surface = _surface_inventory(report)
        if surface > 0:
            findings.append(
                _fail(
                    f"the player built a Web Audio surface (contexts, worklets, processors: "
                    f"{surface} item(s)) but the shim measured no output blocks; the "
                    "silent-output guard cannot run on an unmeasured surface, so the lane "
                    "fails closed until the shim measures this architecture"
                )
            )
        else:
            findings.append(
                _warning(
                    "no Web Audio output surface was observed; the lane fell back to the "
                    "API-level markers and the headless output stays unverified (spec 01 fallback)"
                )
            )
        return findings
    # The silence verdict reads the output-side events only: a build could
    # create loud clip buffers it never schedules, and input RMS must not
    # mask a silent output.
    peak = max((event.rms for event in events), default=0.0)
    if peak < SILENT_RMS:
        findings.append(
            _fail(f"the Web output measured silent (peak RMS {peak:.4f} under {SILENT_RMS})")
        )
        return findings
    measurement = measure_inertness(events)
    if measurement is None:
        findings.append(
            _fail(
                "the measurement could not attribute the cue windows from audible output; "
                "the dry window carried no audible block or the player broke the "
                "sequential playback this measurement reads"
            )
        )
    elif measurement.shaped_rms < measurement.dry_rms / SHAPED_SILENCE_DIVISOR:
        findings.append(
            _fail(
                f"the shaped output measured silent (RMS {measurement.shaped_rms:.4f} against "
                f"dry {measurement.dry_rms:.4f}): a silent-output regression or a muted shaped "
                "voice on Web"
            )
        )
    elif not INERT_BAND[0] <= measurement.ratio <= INERT_BAND[1]:
        findings.append(
            _fail(
                f"the shaped cue measured outside the inert band (ratio {measurement.ratio:.3f}, "
                f"band {INERT_BAND[0]:.2f}-{INERT_BAND[1]:.2f}): OnAudioFilterRead appears to run "
                "on Web, contradicting the recorded platform facts; update the W-CI record"
            )
        )
    else:
        findings.append(
            _note(
                "chains and graphs are inert on Web (measured): the shaped cue played "
                f"unshaped at ratio {measurement.ratio:.3f} of its dry level; this is the "
                "W-CI limitation the lane records"
            )
        )
    underruns = _coerce_int(report.get("underruns"))
    if underruns > 0:
        findings.append(_note(f"{underruns} scheduled start(s) fired behind the audio clock"))
    page_errors = _as_list(report.get("errors"))
    if page_errors:
        shown = "; ".join(str(entry) for entry in page_errors[:3])
        findings.append(_warning(f"the page reported {len(page_errors)} error(s): {shown}"))
    dropped = _coerce_int(report.get("droppedEvents"))
    if dropped > 0:
        findings.append(
            _warning(
                f"the shim dropped {dropped} event(s) at its record cap; the report is partial"
            )
        )
    return findings


def stage_serve_copy(build_dir: Path, serve_dir: Path, shim_path: Path) -> Path:
    """Copy the build, inject the shim ahead of Unity's loader, and return the index."""
    index_path = build_dir / "index.html"
    if not index_path.is_file():
        raise DriveFailure(f"the WebGL build has no index.html to serve: {build_dir}")
    if not shim_path.is_file():
        raise DriveFailure(f"the Web Audio shim is missing: {shim_path}")
    if serve_dir.exists():
        shutil.rmtree(serve_dir)
    shutil.copytree(build_dir, serve_dir)
    text = index_path.read_text(encoding="utf-8")
    lowered = text.lower()
    anchor = lowered.find("<head")
    if anchor < 0:
        raise DriveFailure("the served index.html has no <head> tag; the shim cannot load first.")
    closing = text.find(">", anchor)
    if closing < 0:
        raise DriveFailure("the served index.html has a malformed <head> tag.")
    insert_at = closing + 1
    patched = text[:insert_at] + "\n    " + SHIM_SCRIPT_TAG + text[insert_at:]
    (serve_dir / "index.html").write_text(patched, encoding="utf-8")
    shutil.copy2(shim_path, serve_dir / "shim.js")
    return serve_dir / "index.html"


def _free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        probe.bind(("127.0.0.1", 0))
        return int(probe.getsockname()[1])


class _FileHandler(http.server.SimpleHTTPRequestHandler):
    def end_headers(self) -> None:
        if self.path.startswith("/" + BRIDGE_PAGE_NAME):
            self.send_header("Cross-Origin-Opener-Policy", "same-origin")
            self.send_header("Cross-Origin-Embedder-Policy", "require-corp")
        super().end_headers()

    def log_message(self, format: str, *args: object) -> None:  # noqa: A002 - http.server's name
        pass


class HttpFileServer:
    """Serves one folder on this computer, for which a browser allows an audio worklet."""

    def __init__(self, root: Path, port: int = 0) -> None:
        self._root = root
        self._requested_port = port
        self._server: http.server.ThreadingHTTPServer | None = None
        self.port = 0

    def start(self) -> None:
        handler = partial(_FileHandler, directory=str(self._root))
        try:
            self._server = http.server.ThreadingHTTPServer(
                ("127.0.0.1", self._requested_port), handler
            )
        except OSError as error:
            raise DriveFailure(f"the file server did not start: {error}") from error
        self.port = int(self._server.server_address[1])
        threading.Thread(target=self._server.serve_forever, daemon=True).start()

    def stop(self) -> None:
        if self._server is not None:
            self._server.shutdown()
            self._server.server_close()
            self._server = None


def _stop_process(process: subprocess.Popen[bytes] | None) -> None:
    if process is None or process.poll() is not None:
        return
    if sys.platform == "win32":
        subprocess.run(  # noqa: S603 - fixed system command with a numeric process id.
            ["taskkill", "/PID", str(process.pid), "/T", "/F"],  # noqa: S607 - Windows system utility.
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            check=False,
        )
    else:
        with contextlib.suppress(ProcessLookupError):
            os.killpg(os.getpgid(process.pid), 9)
    with contextlib.suppress(subprocess.TimeoutExpired):
        process.wait(timeout=5)


def find_browser(override: str) -> str:
    """Locate one Chromium-family executable, failing with the searched paths."""
    candidate = override.strip()
    if candidate:
        if Path(candidate).is_file():
            return candidate
        resolved = shutil.which(candidate)
        if resolved:
            return resolved
        raise DriveFailure(f"the configured browser does not exist: {candidate}")
    searched: list[str] = []
    for name in LINUX_BROWSER_NAMES:
        path = shutil.which(name)
        if path:
            return path
        searched.append(name)
    if sys.platform == "win32":
        for variable, suffix in WINDOWS_BROWSER_PATHS:
            root = os.environ.get(variable, "")
            path = str(Path(root) / suffix) if root else ""
            searched.append(path or variable)
            if path and Path(path).is_file():
                return path
    elif sys.platform == "darwin":
        for path in MAC_BROWSER_PATHS:
            searched.append(path)
            if Path(path).is_file():
                return path
    listing = ", ".join(searched)
    raise DriveFailure(
        "no Chromium-family browser was found (searched: "
        f"{listing}). Install Chrome, Chromium, or Edge, or pass "
        "--browser / DXAUDIO_WEB_BROWSER."
    )


def browser_arguments(cdp_port: int, profile_dir: Path, url: str) -> list[str]:
    """The headless launch flags: autoplay lifted, CDP open, software WebGL."""
    return [
        "--headless=new",
        "--autoplay-policy=no-user-gesture-required",
        f"--remote-debugging-port={cdp_port}",
        f"--user-data-dir={profile_dir}",
        "--remote-allow-origins=*",
        "--no-sandbox",
        "--disable-gpu",
        "--enable-unsafe-swiftshader",
        "--disable-dev-shm-usage",
        "--no-first-run",
        "--disable-extensions",
        "--disable-background-networking",
        url,
    ]


class CdpConnection:
    """A minimal DevTools client: one websocket, evaluate calls, nothing else.

    The standard library has no websocket client, and the lane must stay
    dependency-free, so this speaks the frames the DevTools socket needs:
    client-side masking, text frames, ping/pong, close, and reassembly.
    """

    def __init__(self, host: str, port: int, path: str, timeout_seconds: float = 10.0) -> None:
        self._socket = socket.create_connection((host, port), timeout=timeout_seconds)
        try:
            self._timeout_seconds = timeout_seconds
            self._next_id = 0
            key = base64.b64encode(os.urandom(16)).decode("ascii")
            request = (
                f"GET {path} HTTP/1.1\r\n"
                f"Host: {host}:{port}\r\n"
                "Upgrade: websocket\r\n"
                "Connection: Upgrade\r\n"
                f"Sec-WebSocket-Key: {key}\r\n"
                "Sec-WebSocket-Version: 13\r\n"
                "\r\n"
            )
            self._send_all(request.encode("ascii"))
            expected = base64.b64encode(
                hashlib.sha1((key + WEBSOCKET_GUID).encode("ascii")).digest()  # noqa: S324 - RFC 6455 mandates SHA-1 here.
            ).decode("ascii")
            response = self._read_http_head()
            header_lines = response.split("\r\n")
            status_parts = header_lines[0].split() if header_lines else []
            if len(status_parts) < 2 or status_parts[1] != "101":
                raise DriveFailure(f"the browser refused the DevTools upgrade: {header_lines[0]!r}")
            headers: dict[str, str] = {}
            for line in header_lines[1:]:
                name, separator, value = line.partition(":")
                if separator:
                    headers[name.strip().lower()] = value.strip()
            if headers.get("sec-websocket-accept", "") != expected:
                raise DriveFailure("the browser returned a wrong Sec-WebSocket-Accept value.")
        except BaseException:
            self._socket.close()
            raise

    def call(self, method: str, **parameters: object) -> dict[str, object]:
        """Send one DevTools command and return its result, skipping events."""
        self._next_id += 1
        message_id = self._next_id
        request = json.dumps({"id": message_id, "method": method, "params": parameters})
        self._send_text(request)
        deadline = time.monotonic() + self._timeout_seconds
        while True:
            if time.monotonic() > deadline:
                raise DriveFailure(f"the browser did not answer {method} in time.")
            try:
                payload = _as_mapping(json.loads(self._read_message()))
            except ValueError as error:
                raise DriveFailure(f"the browser sent invalid JSON: {error}") from error
            if payload is None or payload.get("id") != message_id:
                continue
            if "error" in payload:
                raise DriveFailure(f"{method} failed: {payload['error']!s}")
            result = _as_mapping(payload.get("result"))
            return result if result is not None else {}

    def evaluate(self, expression: str, *, await_promise: bool = False) -> object:
        result = self.call(
            "Runtime.evaluate",
            expression=expression,
            returnByValue=True,
            awaitPromise=await_promise,
        )
        if "exceptionDetails" in result:
            raise DriveFailure(f"the page evaluation failed: {result['exceptionDetails']!s}")
        inner = _as_mapping(result.get("result"))
        if inner is None:
            return None
        return inner.get("value")

    def navigate(self, url: str) -> None:
        self.call("Page.navigate", url=url)
        if not _wait_for_document_ready(self, 10.0):
            raise DriveFailure(f"the browser did not open {url} in time.")

    def evaluate_text(self, expression: str) -> str:
        value = self.evaluate(expression)
        return value if isinstance(value, str) else ""

    def click(self, x: int, y: int) -> None:
        """Dispatch one synthetic left click in case the player waits for a gesture."""
        for phase in ("mousePressed", "mouseReleased"):
            self.call(
                "Input.dispatchMouseEvent",
                type=phase,
                x=x,
                y=y,
                button="left",
                clickCount=1,
            )

    def close(self) -> None:
        with contextlib.suppress(OSError, DriveFailure):
            self._send_frame(0x8, b"")
        with contextlib.suppress(OSError):
            self._socket.close()

    def _send_all(self, payload: bytes) -> None:
        try:
            self._socket.sendall(payload)
        except OSError as error:
            raise DriveFailure(f"the DevTools socket write failed: {error}") from error

    def _recv_exact(self, count: int) -> bytes:
        chunks: list[bytes] = []
        remaining = count
        while remaining > 0:
            try:
                chunk = self._socket.recv(min(remaining, 65536))
            except OSError as error:
                raise DriveFailure(f"the DevTools socket read failed: {error}") from error
            if not chunk:
                raise DriveFailure("the DevTools socket closed mid-frame.")
            chunks.append(chunk)
            remaining -= len(chunk)
        return b"".join(chunks)

    def _read_http_head(self) -> str:
        data = b""
        while b"\r\n\r\n" not in data and len(data) < 16384:
            data += self._recv_exact(1)
        return data.decode("ascii", errors="replace")

    def _send_frame(self, opcode: int, payload: bytes) -> None:
        header = bytes([0x80 | opcode])
        length = len(payload)
        mask_bit = 0x80
        if length < 126:
            header += bytes([mask_bit | length])
        elif length <= 0xFFFF:
            header += bytes([mask_bit | 126]) + struct.pack(">H", length)
        else:
            header += bytes([mask_bit | 127]) + struct.pack(">Q", length)
        mask = os.urandom(4)
        masked = bytes(byte ^ mask[index % 4] for index, byte in enumerate(payload))
        self._send_all(header + mask + masked)

    def _send_text(self, text: str) -> None:
        self._send_frame(0x1, text.encode("utf-8"))

    def _read_frame(self) -> tuple[int, bool, bytes]:
        first, second = self._recv_exact(2)
        opcode = first & 0x0F
        final = bool(first & 0x80)
        masked = bool(second & 0x80)
        length = second & 0x7F
        if length == 126:
            length = struct.unpack(">H", self._recv_exact(2))[0]
        elif length == 127:
            length = struct.unpack(">Q", self._recv_exact(8))[0]
        if length > MAX_FRAME_BYTES:
            raise DriveFailure(
                f"the browser sent a {length}-byte DevTools frame; the cap is {MAX_FRAME_BYTES}."
            )
        mask = self._recv_exact(4) if masked else b""
        payload = self._recv_exact(length)
        if masked:
            payload = bytes(byte ^ mask[index % 4] for index, byte in enumerate(payload))
        return opcode, final, payload

    def _read_message(self) -> str:
        fragments: list[bytes] = []
        while True:
            opcode, final, payload = self._read_frame()
            if opcode == 0x8:
                raise DriveFailure("the browser closed the DevTools socket.")
            if opcode == 0x9:
                self._send_frame(0xA, payload)
                continue
            if opcode in (0x1, 0x2, 0x0):
                fragments.append(payload)
                if final:
                    break
        return b"".join(fragments).decode("utf-8", errors="replace")


def _page_target_url(
    cdp_port: int, timeout_seconds: float, browser: subprocess.Popen[bytes]
) -> str:
    """Return the page target's websocket URL once the DevTools socket listens."""
    listing_url = f"http://127.0.0.1:{cdp_port}/json/list"
    deadline = time.monotonic() + timeout_seconds
    request = urllib.request.Request(listing_url, method="GET")
    while time.monotonic() < deadline:
        status = browser.poll()
        if status is not None:
            raise DriveFailure(
                f"the browser exited with code {status} before exposing a page target."
            )
        try:
            with urllib.request.urlopen(request, timeout=2) as response:  # noqa: S310 - fixed loopback URL.
                targets = _as_list(json.loads(response.read().decode("utf-8")))
        except (OSError, http.client.HTTPException, ValueError):
            targets = _as_list([])
        if targets is not None:
            for target in targets:
                mapping = _as_mapping(target)
                if mapping is None:
                    continue
                url = mapping.get("webSocketDebuggerUrl")
                if mapping.get("type") == "page" and isinstance(url, str) and url:
                    return url
        time.sleep(0.2)
    raise DriveFailure(f"the browser never exposed a page target on port {cdp_port}.")


def _connect_to_page(
    cdp_port: int, timeout_seconds: float, browser: subprocess.Popen[bytes]
) -> CdpConnection:
    websocket_url = _page_target_url(cdp_port, timeout_seconds, browser)
    parts = urllib.parse.urlsplit(websocket_url)
    host = parts.hostname or "127.0.0.1"
    port = parts.port or cdp_port
    return CdpConnection(host, port, parts.path or "/", timeout_seconds=10.0)


def _wait_for_document_ready(connection: PageConnection, timeout_seconds: float) -> bool:
    deadline = time.monotonic() + timeout_seconds
    while time.monotonic() < deadline:
        state = connection.evaluate_text(READY_PROBE_EXPRESSION)
        if state in ("interactive", "complete"):
            return True
        time.sleep(0.25)
    return False


def _read_report(connection: PageConnection) -> tuple[dict[str, object], str]:
    """Read the shim report once, returning it (possibly empty) with a problem note.

    The report read never raises: a broken socket or malformed payload must
    still return whatever evidence exists so the caller can keep it.
    """
    try:
        raw = connection.evaluate_text(REPORT_EXPRESSION)
    except DriveFailure as error:
        return {}, f"the report could not be read ({error})"
    if not raw:
        return {}, "the shim never installed window.__audioReport"
    try:
        report = _as_mapping(json.loads(raw))
    except ValueError as error:
        return {}, f"the shim report was not valid JSON ({error})"
    if report is None:
        return {}, "the shim report is not a JSON object"
    return report, ""


def _run_page_script(
    connection: PageConnection, base_url: str, name: str, call: str, arguments: Sequence[object]
) -> object:
    """Call one function of a page script in an empty page without the shim."""
    script = Path(__file__).resolve().with_name(name)
    source = (script.parents[2] / BRIDGE_SOURCE).read_text(encoding="utf-8")
    values = ", ".join(json.dumps(value) for value in (source, *arguments))
    try:
        connection.navigate(f"{base_url}/{BRIDGE_PAGE_NAME}")
        connection.evaluate(script.read_text(encoding="utf-8") + "\nundefined;")
        # A worklet voice starts with a click here too.
        connection.click(20, 20)
        return connection.evaluate(f"window.{call}({values})", await_promise=True)
    except DriveFailure as error:
        print(f"WebGL drive: {call} failed ({error}).", flush=True)
        return None


def _render_bridge(connection: PageConnection, base_url: str) -> object:
    """Render the Web Audio bridge in this browser, sample by sample."""
    return _run_page_script(connection, base_url, BRIDGE_RENDER_NAME, "__renderBridge", ())


def _stall_summary(report: Mapping[str, object]) -> str:
    """Summarize what the shim saw when the done marker never arrived."""
    markers = _as_list(report.get("events"))
    marker_count = len(markers) if markers is not None else 0
    return (
        f"started={report.get('started')}, peak RMS={report.get('rms')}, "
        f"done={report.get('done')}, played={report.get('played')}, "
        f"events={marker_count}, errors={report.get('errors')}"
    )


def _sleep_while_alive(browser_process: BrowserState, seconds: float) -> bool:
    """Sleep up to ``seconds`` while polling for unexpected browser exit."""
    end = time.monotonic() + max(0.0, seconds)
    while time.monotonic() < end:
        if browser_process.poll() is not None:
            return False
        remaining = end - time.monotonic()
        time.sleep(min(0.25, max(0.01, remaining)))
    return browser_process.poll() is None


def _activate_blank_tab(
    connection: CdpConnection, page_url_prefix: str
) -> tuple[str, str, float] | None:
    """Put another tab in front. Returns the page, the new tab and the time, or None."""
    page_id = ""
    blank_id = ""
    try:
        targets = connection.call("Target.getTargets")
        fallback_page_id = ""
        for entry in _as_list(targets.get("targetInfos")) or []:
            mapping = _as_mapping(entry)
            if (
                mapping
                and mapping.get("type") == "page"
                and isinstance(mapping.get("targetId"), str)
            ):
                candidate_id = str(mapping["targetId"])
                candidate_url = str(mapping.get("url") or "")
                if page_url_prefix and candidate_url.startswith(page_url_prefix):
                    page_id = candidate_id
                    break
                if not fallback_page_id:
                    fallback_page_id = candidate_id
        page_id = page_id or fallback_page_id
        if page_id:
            created = connection.call("Target.createTarget", url="about:blank")
            blank_id = str(created.get("targetId") or "")
        if blank_id:
            started = time.monotonic()
            connection.call("Target.activateTarget", targetId=blank_id)
            time.sleep(0.15)
            if connection.evaluate("document.hidden === true") is True:
                return page_id, blank_id, started
            connection.call("Target.activateTarget", targetId=page_id)
            connection.call("Target.closeTarget", targetId=blank_id)
    except DriveFailure:
        pass
    return None


def _run_visibility_cycle(
    connection: PageConnection,
    browser_process: BrowserState,
    hide_seconds: float,
    page_url_prefix: str = "",
) -> None:
    """Hide the page tab for ``hide_seconds`` and show it again via CDP or visibilitychange."""
    connection.evaluate("window.__audioReport.visibility.triggered = true;")
    tabs = (
        _activate_blank_tab(connection, page_url_prefix)
        if isinstance(connection, CdpConnection)
        else None
    )
    if tabs is not None:
        mode = "cdp-tab"
        started = tabs[2]
    else:
        # A hidden page gets no frames, so hold them too.
        mode = "event-emulated"
        started = time.monotonic()
        connection.evaluate(
            "(() => {"
            "const native = window.requestAnimationFrame; const held = [];"
            "window.requestAnimationFrame = (callback) => { held.push(callback); return 0; };"
            "window.__showFrames = () => { window.requestAnimationFrame = native;"
            " held.forEach((callback) => native.call(window, callback)); };"
            "Object.defineProperty(document, 'hidden', { configurable: true, get: () => true });"
            "Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'hidden' });"
            "document.dispatchEvent(new Event('visibilitychange'));"
            "})()"
        )

    connection.evaluate(f"window.__audioReport.visibility.mode = {json.dumps(mode)};")
    remaining_hide = max(0.0, hide_seconds - (time.monotonic() - started))
    alive = _sleep_while_alive(browser_process, remaining_hide)
    hidden_elapsed = time.monotonic() - started
    if not alive:
        return

    if tabs is not None and isinstance(connection, CdpConnection):
        with contextlib.suppress(DriveFailure):
            connection.call("Target.activateTarget", targetId=tabs[0])
        with contextlib.suppress(DriveFailure):
            connection.call("Target.closeTarget", targetId=tabs[1])
    else:
        connection.evaluate(
            "(() => {"
            "Object.defineProperty(document, 'hidden', { configurable: true, get: () => false });"
            "Object.defineProperty(document, 'visibilityState', { configurable: true, get: () => 'visible' });"
            "document.dispatchEvent(new Event('visibilitychange'));"
            "window.__showFrames();"
            "})()"
        )

    connection.evaluate(
        f"window.__audioReport.visibility.hiddenWallSeconds = {hidden_elapsed:.3f};"
    )


def _click_when_silent(page: EnginePage, timeout_seconds: float) -> None:
    """Make the page's first click when its live voice waits for it."""
    if page.wait_for_log(WAITING_FOR_CLICK_LOG, timeout_seconds):
        time.sleep(1.5)
        page.click(300, 200)


def _poll_for_report(
    connection: PageConnection,
    browser_process: BrowserState,
    timeout_seconds: float,
    hide_seconds: float = 0.0,
    page_url_prefix: str = "",
) -> tuple[dict[str, object], str]:
    """Poll until the shim records the done marker, then read the full report.

    The second element names why the marker never arrived; it stays empty on a
    finished run. Neither a broken socket nor a malformed report raises here:
    the caller keeps whatever partial evidence exists.
    """
    deadline = time.monotonic() + timeout_seconds
    visibility_handled = False
    while time.monotonic() < deadline:
        if browser_process.poll() is not None:
            stall = (
                f"the browser exited with code {browser_process.returncode} "
                "before the smoke finished"
            )
            break
        try:
            finished = connection.evaluate(DONE_PROBE_EXPRESSION)
        except DriveFailure as error:
            stall = f"the page stopped answering ({error})"
            break
        if finished is True:
            stall = ""
            break
        if not visibility_handled and hide_seconds > 0.0:
            try:
                vis_ready = connection.evaluate(VISIBILITY_READY_PROBE_EXPRESSION) is True
            except DriveFailure:
                vis_ready = False
            if vis_ready:
                visibility_handled = True
                try:
                    _run_visibility_cycle(
                        connection, browser_process, hide_seconds, page_url_prefix
                    )
                except DriveFailure as error:
                    stall = f"the visibility cycle failed ({error})"
                    break
        time.sleep(0.15 if not visibility_handled and hide_seconds > 0.0 else 0.5)
    else:
        stall = f"the smoke never reached its done marker within {timeout_seconds:.0f} s"
    report, problem = _read_report(connection)
    if stall:
        return report, f"{stall} ({problem or _stall_summary(report)})"
    if report:
        return report, ""
    return {}, problem or "the smoke finished but produced no report"


def _refuse_related_paths(build_dir: Path, workspace_dir: Path) -> None:
    """Refuse a report workspace and build directory that contain each other.

    The cleanup removes the workspace before staging the serve copy, and
    ``copytree`` recurses, so overlap in either direction would delete the
    build or copy it into itself.
    """
    build = build_dir.resolve()
    workspace = workspace_dir.resolve()
    if build == workspace or workspace in build.parents or build in workspace.parents:
        raise DriveFailure(
            f"the report workspace {workspace} overlaps the build directory {build}; "
            "pass a --report-dir outside the build."
        )


@contextlib.contextmanager
def _open_browser(
    options: DriveOptions, url: str, profile_dir: Path
) -> Generator[tuple[PageConnection, BrowserState]]:
    """Open the page in Chromium itself, or in an engine that Playwright starts."""
    if options.engine != "chromium":
        page = EnginePage(options.engine)
        print(f"WebGL drive: {options.engine} {page.version}.", flush=True)
        try:
            page.navigate(url)
            yield page, page
        finally:
            page.close()
        return

    browser = find_browser(options.browser)
    cdp_port = options.cdp_port if options.cdp_port > 0 else _free_port()
    print(f"WebGL drive: launching {browser} headless on CDP port {cdp_port}.", flush=True)
    process = subprocess.Popen(  # noqa: S603 - browser path is resolved by find_browser.
        [browser, *browser_arguments(cdp_port, profile_dir, url)],
        stdout=subprocess.DEVNULL,
        stderr=subprocess.DEVNULL,
        start_new_session=sys.platform != "win32",
    )
    connection: CdpConnection | None = None
    try:
        connection = _connect_to_page(cdp_port, 30.0, process)
        yield connection, process
    finally:
        if connection is not None:
            connection.close()
        _stop_process(process)


def _first_click(connection: PageConnection, options: DriveOptions) -> None:
    if options.engine != "chromium":
        _click_when_silent(cast("EnginePage", connection), options.timeout_seconds)
        return
    if _wait_for_document_ready(connection, 30.0):
        try:
            connection.click(20, 20)
        except DriveFailure as error:
            detail = options.redact(str(error))
            print(f"WebGL drive: the synthetic click was refused ({detail}).", flush=True)


def _prepare_worklet(serve_dir: Path, worklet: bool) -> None:
    folder = serve_dir / WORKLET_FOLDER
    if not worklet:
        shutil.rmtree(folder, ignore_errors=True)
    elif not folder.is_dir():
        raise DriveFailure(
            f"the WebGL build has no {WORKLET_FOLDER}, so its live voices cannot render on the "
            "audio thread. Build it again, or pass --worklet off."
        )


def run_drive(options: DriveOptions) -> int:
    """Serve the build, drive it headless, judge the report, and keep the evidence."""
    shim_path = Path(__file__).resolve().with_name(SHIM_NAME)
    started = time.monotonic()
    serve_dir = options.report_dir / "webgl-serve"
    profile_dir = options.report_dir / "browser-profile"
    report_path = options.report_dir / "webgl-drive-report.json"
    live_only = options.engine != "chromium"
    _refuse_related_paths(options.build_dir, serve_dir)
    _refuse_related_paths(options.build_dir, profile_dir)
    options.report_dir.mkdir(parents=True, exist_ok=True)
    report_path.unlink(missing_ok=True)
    index_path = stage_serve_copy(options.build_dir, serve_dir, shim_path)
    _prepare_worklet(serve_dir, options.worklet)
    (serve_dir / BRIDGE_PAGE_NAME).write_text("<!DOCTYPE html><p>Listening.</p>", encoding="utf-8")
    server = HttpFileServer(serve_dir, options.port)
    try:
        server.start()
        base_url = f"http://127.0.0.1:{server.port}"
        query = f"?liveSeconds={options.live_seconds:g}&hideSeconds={options.hide_seconds:g}"
        url = f"{base_url}/{index_path.name}{query}{'&liveOnly=1' if live_only else ''}"
        if options.engine == "webkit":
            url += "&holdSound=1"
        print(f"WebGL drive: serving {serve_dir} on port {server.port}.", flush=True)
        with _open_browser(options, url, profile_dir) as (connection, browser):
            # One limit for both waits, so that the report is written before the limit of the CI step.
            opened = time.monotonic()
            _first_click(connection, options)
            report, stall = _poll_for_report(
                connection,
                browser,
                max(0.0, options.timeout_seconds - (time.monotonic() - opened)),
                options.hide_seconds,
                f"{base_url}/",
            )
            bridge_render = _render_bridge(connection, base_url) if report else None
    finally:
        server.stop()
    drum_findings = [] if live_only else compare_drum_buffers(report, options.build_dir)
    if report:
        report["bridgeRender"] = bridge_render
        report_path.write_text(
            json.dumps(report, indent=2, ensure_ascii=False) + "\n", encoding="utf-8"
        )
        print(
            f"WebGL drive: report read in {time.monotonic() - started:.1f}s -> {report_path}",
            flush=True,
        )
    else:
        print(
            f"WebGL drive: no report to keep after {time.monotonic() - started:.1f}s.",
            flush=True,
        )
    require_visibility = options.hide_seconds > 0.0
    if live_only:
        findings = evaluate_live_only(
            report,
            require_visibility=require_visibility,
            live_seconds=options.live_seconds,
            engine=options.engine,
        )
    else:
        _print_measurement(report)
        findings = evaluate_report(
            report, require_visibility=require_visibility, live_seconds=options.live_seconds
        )
    findings.extend(drum_findings)
    if report:
        findings.extend(evaluate_worklet_choice(report, options.worklet))
        findings.extend(evaluate_bridge_render(bridge_render))
    if stall:
        findings.insert(0, _fail(stall))
    _raise_failures(findings, options.redact)
    _write_step_summary(report_path, findings, options.redact)
    print("WebGL drive PASSED.", flush=True)
    return 0


def _raise_failures(findings: Sequence[Finding], redact: Callable[[str], str]) -> None:
    """Print each note and warning. The CLI prints the exception once with all failures."""
    failures: list[str] = []
    for finding in findings:
        message = redact(finding.message)
        if finding.severity == "fail":
            failures.append(message)
        else:
            prefix = "::warning::" if finding.severity == "warning" else ""
            print(f"{prefix}{message}", flush=True)
    if failures:
        raise DriveFailure("\n".join(failures))


def evaluate_worklet_page(result: object, engine: str) -> list[Finding]:
    """Judge the shipped bridge and worklet in an empty page, where each sample is recorded."""
    page = _as_mapping(result)
    if page is None:
        return [_fail(f"{engine} did not play the worklet")]
    if page.get("state") != LIVE_GRAPH_READY:
        return [_fail(f"{engine} did not load the worklet: {page.get('problem') or page}")]
    findings: list[Finding] = []
    for key, label in (
        ("gapsBeforeStall", "before the stall"),
        ("gapsAfterStall", "in a page stall of 250 ms"),
        ("gapsAfterOtherVoices", "while other voices started"),
        ("gapsAfterShow", "after the page showed again"),
    ):
        gaps = _coerce_int(page.get(key))
        if gaps > 0:
            findings.append(_fail(f"{engine} had {gaps} gap(s) {label}"))
    if _coerce_int(page.get("gapsOfBlockedThread")) == 0:
        findings.append(_fail(f"{engine} counted no gap when the audio thread stood still"))
    others = _coerce_int(page.get("otherVoices"))
    playing = _coerce_int(page.get("otherVoicesPlaying"))
    if playing < others:
        findings.append(_fail(f"{engine} played only {playing} of {others} later voices"))
    loudest = -200.0
    for key in ("stallStepDecibels", "hideStepDecibels"):
        step = _optional_finite_float(page.get(key))
        if step is None or step > BRIDGE_MAX_CLICK_DBFS:
            findings.append(_fail(f"{engine} clicked ({key} {step} dBFS)"))
        else:
            loudest = max(loudest, step)
    findings.extend(
        _fail(f"{engine} was silent ({key})")
        for key in ("stallLevel", "shownLevel", "restartedLevel")
        if _coerce_float(page.get(key)) < SILENT_RMS
    )
    for key in ("hiddenLevel", "stoppedLevel"):
        level = _optional_finite_float(page.get(key))
        _limit(findings, f"{engine} {key}", level, BRIDGE_MAX_HIDDEN_RMS, "RMS")
    changes = [_optional_finite_float(v) for v in _as_list(page.get("changeMilliseconds")) or []]
    worst = None if not changes or None in changes else max(v for v in changes if v is not None)
    limit = WEBKIT_MAX_PARAM_LATENCY_MS if engine == "webkit" else LIVE_MAX_PARAM_LATENCY_MS
    _limit(findings, f"{engine}, the time until a change sounds", worst, limit, "ms")
    if not findings:
        findings.append(
            _note(
                f"{engine} played the worklet: 0 gaps, also in a page stall of 250 ms, loudest step "
                f"{loudest:.1f} dBFS, a change sounds after at most {worst or 0.0:.1f} ms, "
                f"{playing + 1} voices"
            )
        )
    return findings


def run_listen(engine: str, report_dir: Path, live_seconds: float) -> int:
    """Render the bridge and play the worklet in an empty page of one browser, without a build."""
    repository = Path(__file__).resolve().parents[2]
    serve_dir = report_dir / "listen-serve"
    shutil.rmtree(serve_dir, ignore_errors=True)
    serve_dir.mkdir(parents=True)
    (serve_dir / BRIDGE_PAGE_NAME).write_text("<!DOCTYPE html><p>Listening.</p>", encoding="utf-8")
    worklet = repository / WORKLET_SOURCE
    shutil.copy2(worklet / "dxaudio-worklet.js", serve_dir)
    module = (worklet / "dxaudio-worklet.wasm.bytes").read_bytes()
    (serve_dir / "dxaudio-worklet.wasm.gz").write_bytes(gzip.compress(module))
    server = HttpFileServer(serve_dir)
    server.start()
    try:
        page = EnginePage(engine)
        print(f"WebGL listen: {engine} {page.version}.", flush=True)
        try:
            base_url = f"http://127.0.0.1:{server.port}"
            bridge = _render_bridge(page, base_url)
            settings = {"voices": 4, "seconds": live_seconds}
            played = _run_page_script(
                page, base_url, WORKLET_PAGE_NAME, "__playWorklet", ("/", settings)
            )
        finally:
            page.close()
    finally:
        server.stop()
    report = {"engine": engine, "version": page.version, "bridge": bridge, "worklet": played}
    (report_dir / f"webgl-listen-{engine}.json").write_text(
        json.dumps(report, indent=2) + "\n", encoding="utf-8"
    )
    findings = evaluate_bridge_render(bridge) + evaluate_worklet_page(played, engine)
    _raise_failures(findings, _identity)
    print("WebGL listen PASSED.", flush=True)
    return 0


def _print_measurement(report: Mapping[str, object]) -> None:
    started = _coerce_int(report.get("started"))
    peak = _coerce_float(report.get("rms"))
    print(
        f"WebGL audio surface: {started} scheduled start(s), peak RMS {peak:.4f}, "
        f"{_coerce_int(report.get('underruns'))} late start(s).",
        flush=True,
    )
    measurement = measure_inertness(_audio_events(report))
    if measurement is None:
        print("WebGL inert measurement: unavailable for this report.", flush=True)
    else:
        print(
            f"WebGL inert measurement (red): dry RMS {measurement.dry_rms:.4f} "
            f"({measurement.dry_events} block(s)), shaped RMS {measurement.shaped_rms:.4f} "
            f"({measurement.shaped_events} block(s)), ratio {measurement.ratio:.3f} "
            f"(expected {EXPECTED_RATIO}, band {INERT_BAND[0]:.2f}-{INERT_BAND[1]:.2f}).",
            flush=True,
        )
    synthetic = _as_mapping(report.get("synthetic"))
    if synthetic is not None:
        print(
            f"WebGL synthetic cue: played={synthetic.get('played')}, "
            f"warmClips={_coerce_int(synthetic.get('warmClips'))}, "
            f"peak RMS {_coerce_float(synthetic.get('peakRms')):.4f}, "
            f"SupportsPerBlockDsp={synthetic.get('supportsPerBlockDsp')}.",
            flush=True,
        )
    live = _as_mapping(report.get("live"))
    if live is not None:
        underruns, max_lead_ms = _live_timing(live)
        lead = "unavailable" if max_lead_ms is None else f"{max_lead_ms:.1f} ms"
        print(
            f"WebGL live measurement (option {live.get('option') or '?'}): "
            f"{_coerce_int(live.get('started'))} chunk(s), "
            f"{_coerce_int(live.get('canceled'))} canceled, "
            f"{underruns} underrun(s), "
            f"{_coerce_int(live.get('gaps'))} gap(s), "
            f"{_coerce_int(live.get('overlaps'))} overlap(s), "
            f"max lead {lead}, "
            f"param latency {_coerce_float(live.get('paramLatencyMs')):.2f} ms, "
            f"p95 CPU {_coerce_float(live.get('p95CpuMs')):.2f} ms.",
            flush=True,
        )
    visibility = _as_mapping(report.get("visibility"))
    if visibility is not None:
        print(
            f"WebGL tab visibility (mode {visibility.get('mode') or '?'}): "
            f"hidden {_coerce_float(visibility.get('hiddenWallSeconds')):.1f} s, "
            f"pre-hide after show {_coerce_int(visibility.get('preHideAudioAfterShow'))}, "
            f"hidden pushes {_coerce_int(visibility.get('pushedWhileHidden'))}, "
            f"resume {_coerce_float(visibility.get('resumeLatencyMs')):.1f} ms, "
            f"underruns delta {_coerce_int(visibility.get('underrunsDelta'))}.",
            flush=True,
        )


def _write_step_summary(
    report_path: Path, findings: Sequence[Finding], redact: Callable[[str], str]
) -> None:
    summary_path = os.environ.get("GITHUB_STEP_SUMMARY", "")
    if not summary_path:
        return
    lines = ["### WebGL drive", "", f"Report: `{report_path.name}`", ""]
    lines.extend(f"- **{finding.severity}**: {redact(finding.message)}" for finding in findings)
    lines.append("")
    with Path(summary_path).open("a", encoding="utf-8", newline="") as summary:
        summary.write("\n".join(lines))


if __name__ == "__main__":
    print(
        "This module runs through unity_validation.py drive.",
        file=sys.stderr,
        flush=True,
    )
    raise SystemExit(2)
