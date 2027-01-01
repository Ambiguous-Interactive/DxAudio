#!/usr/bin/env python3
"""WebGL drive tests: report judgement, staging, CDP framing, and a fake browser."""

from __future__ import annotations

import base64
import hashlib
import json
import os
import shutil
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import unittest
from functools import partial
from pathlib import Path
from typing import TYPE_CHECKING
from unittest.mock import patch

if TYPE_CHECKING:
    from collections.abc import Callable

TESTS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TESTS_DIR.parent.parent
sys.path.insert(0, str(REPO_ROOT / "scripts" / "unity"))
sys.dont_write_bytecode = True

import webgl_drive  # noqa: E402 - the repository module is imported after its path is added.

INDEX_HTML = (
    '<!DOCTYPE html><html><head><meta charset="utf-8">'
    "<title>Unity WebGL</title></head><body>"
    '<script src="Build/smoke.loader.js"></script></body></html>'
)


def _expect_drive_failure(body: Callable[[], object]) -> str:
    try:
        body()
    except webgl_drive.DriveFailure as error:
        return str(error)
    raise AssertionError("expected DriveFailure")


def _event(kind: str, rms: float, when: float = 0.5, duration: float = 0.4) -> dict[str, object]:
    return {"kind": kind, "when": when, "rms": rms, "duration": duration, "channels": 2}


def _report(**overrides: object) -> dict[str, object]:
    report: dict[str, object] = {
        "started": 4,
        "underruns": 0,
        "rms": 0.3545,
        "events": [
            _event("start", 0.3530, 0.5),
            _event("start", 0.3545, 0.9),
            _event("start", 0.1760, 1.7),
            _event("start", 0.1780, 1.8),
            {"kind": "buffer", "rms": 0.3540, "duration": 0.8, "channels": 2},
        ],
        "played": {"dry": True, "shaped": True},
        "done": True,
        "errors": [],
    }
    report.update(overrides)
    return report


class StageServeCopyTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory(prefix="dxaudio webgl drive ")
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.build = self.root / "build"
        (self.build / "Build").mkdir(parents=True)
        (self.build / "index.html").write_text(INDEX_HTML, encoding="utf-8")
        (self.build / "Build" / "smoke.wasm").write_bytes(b"wasm")
        (self.build / "Build" / "smoke.data").write_bytes(b"data")
        self.serve = self.root / "serve"
        self.shim = REPO_ROOT / "scripts" / "unity" / "webgl_shim.js"

    def test_injects_the_shim_before_the_loader(self) -> None:
        index = webgl_drive.stage_serve_copy(self.build, self.serve, self.shim)
        text = index.read_text(encoding="utf-8")
        assert text.index('src="shim.js"') < text.index("smoke.loader.js")
        assert (self.serve / "shim.js").is_file()
        assert 'src="shim.js"' not in (self.build / "index.html").read_text(encoding="utf-8")
        assert list(self.serve.rglob("*.wasm")), "the serve copy keeps the build files"

    def test_requires_an_index(self) -> None:
        message = _expect_drive_failure(
            lambda: webgl_drive.stage_serve_copy(self.root / "missing", self.serve, self.shim)
        )
        assert "no index.html" in message

    def test_rejects_a_headless_document(self) -> None:
        (self.build / "index.html").write_text("<html><body></body></html>", encoding="utf-8")
        message = _expect_drive_failure(
            lambda: webgl_drive.stage_serve_copy(self.build, self.serve, self.shim)
        )
        assert "no <head> tag" in message


class MeasureInertnessTests(unittest.TestCase):
    def _events(self, *triples: tuple[float, float, float]) -> list[webgl_drive.AudioEvent]:
        return [
            webgl_drive.AudioEvent(kind="start", rms=rms, duration=duration, when=when)
            for rms, duration, when in triples
        ]

    def test_splits_the_levels_and_reports_one_half(self) -> None:
        events = self._events(
            (0.3530, 0.4, 0.5),
            (0.3545, 0.4, 0.9),
            (0.1760, 0.4, 1.7),
            (0.1780, 0.4, 1.8),
        )
        measurement = webgl_drive.measure_inertness(events)
        assert measurement is not None
        assert abs(measurement.ratio - 0.5) <= 0.02
        assert measurement.dry_events == 2
        assert measurement.shaped_events == 2

    def test_labels_follow_the_time_gap_not_the_first_level(self) -> None:
        # A short fade-in chunk at the head of the dry cue sits below the
        # shaped level; the time-gap split must keep it in the dry window.
        events = self._events(
            (0.1000, 0.02, 0.5),
            (0.3530, 0.4, 0.52),
            (0.1760, 0.4, 1.7),
            (0.1780, 0.4, 1.72),
        )
        measurement = webgl_drive.measure_inertness(events)
        assert measurement is not None
        assert abs(measurement.ratio - 0.5) <= 0.05
        assert measurement.dry_events == 2

    def test_one_level_pair_measures_ratio_one(self) -> None:
        # Two equal levels measure a ratio near 1, outside the inert band:
        # the evaluator fails the run instead of degrading to a warning.
        events = self._events((0.35, 0.4, 0.5), (0.36, 0.4, 0.9))
        measurement = webgl_drive.measure_inertness(events)
        assert measurement is not None
        assert measurement.ratio > webgl_drive.INERT_BAND[1]

    def test_a_silent_shaped_window_fails_the_shaped_verdict(self) -> None:
        # The window split runs before any level filtering, so an all-silent
        # shaped window stays a window and the evaluator fails the run.
        report = _report(
            rms=0.3545,
            events=[
                _event("start", 0.3530, 0.5),
                _event("start", 0.3545, 0.9),
                _event("start", 0.0, 1.7),
                _event("start", 0.0, 1.8),
            ],
        )
        findings = webgl_drive.evaluate_report(report)
        assert "fail" in [finding.severity for finding in findings]
        assert any("shaped output measured silent" in finding.message for finding in findings)

    def test_durations_of_zero_are_skipped(self) -> None:
        events = self._events((0.35, 0.0, 0.5), (0.36, 0.4, 0.9))
        assert webgl_drive.measure_inertness(events) is None


class EvaluateReportTests(unittest.TestCase):
    def _findings(self, report: dict[str, object]) -> list[str]:
        return [finding.severity for finding in webgl_drive.evaluate_report(report)]

    def _messages(self, report: dict[str, object]) -> list[str]:
        return [finding.message for finding in webgl_drive.evaluate_report(report)]

    def test_passing_report_records_the_inert_finding(self) -> None:
        assert "fail" not in self._findings(_report())
        notes = self._messages(_report())
        assert any("inert on Web" in message for message in notes)

    def test_missing_done_and_played_flags_fail(self) -> None:
        assert "fail" in self._findings(_report(done=False))
        shaped_missing = _report(played={"dry": True, "shaped": False})
        assert any(
            "did not confirm both cues" in message for message in self._messages(shaped_missing)
        )

    def test_silent_output_fails(self) -> None:
        silent = _report(rms=0.0, events=[_event("start", 0.0, 0.5), _event("start", 0.0, 0.9)])
        assert "fail" in self._findings(silent)
        assert any("silent" in message for message in self._messages(silent))

    def test_a_shaped_level_outside_the_band_fails(self) -> None:
        shaped = _report(
            events=[
                _event("start", 0.3530, 0.5),
                _event("start", 0.3545, 0.9),
                _event("start", 0.9500, 1.7),
                _event("start", 0.9800, 1.8),
            ]
        )
        assert "fail" in self._findings(shaped)
        assert any("outside the inert band" in message for message in self._messages(shaped))

    def test_a_uniform_audible_level_fails(self) -> None:
        uniform = _report(
            events=[
                _event("start", 0.3000, 0.5),
                _event("start", 0.3010, 0.9),
                _event("start", 0.2990, 1.7),
                _event("start", 0.3005, 1.8),
            ]
        )
        assert "fail" in self._findings(uniform)
        assert any("outside the inert band" in message for message in self._messages(uniform))

    def test_no_surface_warns_and_stays_green_on_the_markers(self) -> None:
        bare = _report(events=[], started=0, rms=0.0)
        severities = self._findings(bare)
        assert "fail" not in severities
        assert "warning" in severities

    def test_an_unmeasured_surface_fails_closed(self) -> None:
        unmeasured = _report(
            events=[],
            started=0,
            rms=0.0,
            contexts=[{"kind": "live", "sampleRate": 48000, "state": "running"}],
            worklets=1,
        )
        severities = self._findings(unmeasured)
        assert "fail" in severities
        assert any("unmeasured surface" in message for message in self._messages(unmeasured))

    def test_underruns_and_page_errors_are_recorded(self) -> None:
        noisy = _report(underruns=2, errors=["first", "second", "third"])
        messages = self._messages(noisy)
        assert any("2 scheduled start(s)" in message for message in messages)
        assert any("3 error(s)" in message for message in messages)
        truncated = _report(droppedEvents=7)
        assert any("dropped 7 event(s)" in message for message in self._messages(truncated))

    def test_quiet_output_still_measures(self) -> None:
        quiet = _report(
            rms=0.0177,
            events=[
                _event("start", 0.0177, 0.5),
                _event("start", 0.0179, 0.9),
                _event("start", 0.0088, 1.7),
                _event("start", 0.0090, 1.8),
            ],
        )
        severities = self._findings(quiet)
        assert "fail" not in severities
        assert any("inert on Web" in message for message in self._messages(quiet))

    def test_live_phase_events_do_not_pollute_inert_measurement(self) -> None:
        report = _report(
            events=[
                {
                    "kind": "start",
                    "phase": "inert",
                    "when": 0.5,
                    "rms": 0.3530,
                    "duration": 0.4,
                },
                {
                    "kind": "start",
                    "phase": "inert",
                    "when": 0.9,
                    "rms": 0.3545,
                    "duration": 0.4,
                },
                {
                    "kind": "start",
                    "phase": "inert",
                    "when": 1.7,
                    "rms": 0.1760,
                    "duration": 0.4,
                },
                {
                    "kind": "start",
                    "phase": "inert",
                    "when": 1.8,
                    "rms": 0.1780,
                    "duration": 0.4,
                },
                {
                    "kind": "start",
                    "phase": "live",
                    "when": 3.0,
                    "rms": 0.5300,
                    "duration": 0.0116,
                },
                {
                    "kind": "start",
                    "phase": "live",
                    "when": 3.0116,
                    "rms": 0.5300,
                    "duration": 0.0116,
                },
            ]
        )
        assert "fail" not in self._findings(report)
        assert any("inert on Web" in message for message in self._messages(report))

    def test_passing_live_report_passes_and_records_metrics(self) -> None:
        live = {
            "ok": True,
            "option": "B",
            "started": 240,
            "canceled": 7,
            "underruns": 0,
            "reportedUnderruns": 0,
            "gaps": 0,
            "maxGapMs": 0.0,
            "peakRms": 0.5303,
            "maxLeadMs": 111.3,
            "reportedLeadMs": 111.0,
            "preChangeRms": 0.1414,
            "postChangeRms": 0.5303,
            "paramLatencyMs": 18.2,
            "p95CpuMs": 0.42,
        }
        report = _report(live=live)
        assert "fail" not in self._findings(report)
        assert any(
            "live control (option B) passed" in message for message in self._messages(report)
        )

    def test_live_report_fails_on_underrun_gap_lead_or_param_latency(self) -> None:
        base: dict[str, object] = {
            "ok": True,
            "option": "B",
            "started": 240,
            "underruns": 0,
            "reportedUnderruns": 0,
            "gaps": 0,
            "overlaps": 0,
            "maxGapMs": 0.0,
            "peakRms": 0.5303,
            "maxLeadMs": 110.0,
            "reportedLeadMs": 110.0,
            "preChangeRms": 0.1414,
            "postChangeRms": 0.5303,
            "paramLatencyMs": 18.0,
            "p95CpuMs": 0.4,
        }
        assert "fail" in self._findings(_report(live={**base, "underruns": 1}))
        assert "fail" in self._findings(_report(live={**base, "gaps": 1, "maxGapMs": 14.0}))
        assert "fail" in self._findings(_report(live={**base, "overlaps": 1}))
        assert "fail" in self._findings(_report(live={**base, "maxLeadMs": 165.0}))
        assert "fail" in self._findings(_report(live={**base, "paramLatencyMs": 45.0}))
        assert "fail" in self._findings(_report(live={**base, "paramLatencyMs": None}))
        assert "fail" in self._findings(_report(live={**base, "paramLatencyMs": float("nan")}))
        assert "fail" in self._findings(_report(live={**base, "preChangeRms": 0.0}))
        assert "fail" in self._findings(_report(live={**base, "postChangeRms": 0.1414}))
        assert "fail" in self._findings(_report(live={**base, "p95CpuMs": 5.5}))
        assert "fail" in self._findings(_report(live={**base, "p95CpuMs": -1.0}))
        assert "fail" in self._findings(_report(live={**base, "p95CpuMs": None}))
        for duration, severity in ((600.0, "note"), (599.9, "fail"), (None, "fail")):
            live = webgl_drive.evaluate_live_report({**base, "durationSeconds": duration}, 600.0)
            assert [finding.severity for finding in live] == [severity], duration
        assert "fail" in self._findings(_report(live=None))

    def test_visibility_report_passes_and_fails_closed_on_each_violation(self) -> None:
        base: dict[str, object] = {
            "ok": True,
            "mode": "cdp-tab",
            "hideCount": 1,
            "showCount": 1,
            "preHideAudioAfterShow": 0,
            "pushedWhileHidden": 0,
            "resumeLatencyMs": 42.5,
            "postShowRms": 0.45,
            "underrunsDelta": 0,
        }
        assert "fail" not in self._findings(_report(visibility=base))
        assert any(
            "tab hide/show passed" in msg for msg in self._messages(_report(visibility=base))
        )
        for missing in (_report(), _report(visibility=None)):
            for required in (False, True):
                found = webgl_drive.evaluate_report(missing, require_visibility=required)
                assert ("fail" in [finding.severity for finding in found]) is required
        # A report with no measured output at all must still fail for each phase that it lacks.
        bare = _report(events=[], started=0, rms=0.0)
        found = webgl_drive.evaluate_report(bare, require_visibility=True, live_seconds=3.0)
        assert [finding.severity for finding in found].count("fail") == 2
        assert "fail" in self._findings(_report(visibility={**base, "ok": False}))
        assert "fail" in self._findings(_report(visibility={**base, "hideCount": 0}))
        assert "fail" in self._findings(_report(visibility={**base, "showCount": 0}))
        assert "fail" in self._findings(_report(visibility={**base, "preHideAudioAfterShow": 1}))
        assert "fail" in self._findings(_report(visibility={**base, "pushedWhileHidden": 1}))
        assert "fail" in self._findings(_report(visibility={**base, "resumeLatencyMs": 250.0}))
        assert "fail" in self._findings(_report(visibility={**base, "resumeLatencyMs": -1.0}))
        assert "fail" in self._findings(_report(visibility={**base, "resumeLatencyMs": None}))
        assert "fail" in self._findings(_report(visibility={**base, "postShowRms": 0.001}))
        assert "fail" in self._findings(_report(visibility={**base, "underrunsDelta": 1}))

    def test_bridge_render_passes_and_fails_closed_on_each_violation(self) -> None:
        def case(**changes: object) -> dict[str, object]:
            hide: dict[str, object] = {
                "name": "hide",
                "time": 1.1,
                "stepDbfs": changes.pop("stepDbfs", -54.8),
                "hiddenRms": changes.pop("hiddenRms", 0.0),
            }
            base: dict[str, object] = {
                "name": "48 kHz",
                "underruns": 0,
                "playingRms": 0.25,
                "events": [hide],
            }
            return {**base, **changes}

        def severities(cases: object) -> list[str]:
            return [finding.severity for finding in webgl_drive.evaluate_bridge_render(cases)]

        assert severities([case()]) == ["note"]
        assert severities([case(stepDbfs=-40.0)]) == ["note"]
        broken_cases: list[dict[str, object]] = [
            {"stepDbfs": -39.9},
            {"stepDbfs": None},
            {"hiddenRms": 0.01},
            {"hiddenRms": None},
            {"underruns": 1},
            {"playingRms": 0.0},
        ]
        for broken in broken_cases:
            assert severities([case(), case(**broken)]) == ["fail"], broken
        missing_cases: list[object] = [None, [], [{}], [case(events=[])]]
        for missing in missing_cases:
            assert "fail" in severities(missing), missing

    def test_synthetic_report_passes_when_warm_clip_is_audible_and_capability_is_false(
        self,
    ) -> None:
        synthetic: dict[str, object] = {
            "played": True,
            "supportsPerBlockDsp": False,
            "warmClips": 1,
            "started": 4,
            "peakRms": 0.24,
            "clipRms": 0.2748,
            "clipSeconds": 0.6,
            "expectedRms": 0.2748,
            "expectedSeconds": 0.6,
        }
        report = _report(synthetic=synthetic)
        assert "fail" not in self._findings(report)
        assert any("synthetic cue passed" in message for message in self._messages(report))

    def test_synthetic_report_fails_on_silent_or_wrong_capability(self) -> None:
        base: dict[str, object] = {
            "played": True,
            "supportsPerBlockDsp": False,
            "warmClips": 1,
            "started": 4,
            "peakRms": 0.24,
            "clipRms": 0.2748,
            "clipSeconds": 0.6,
            "expectedRms": 0.2748,
            "expectedSeconds": 0.6,
        }
        assert "fail" not in self._findings(_report(synthetic=base))
        assert "fail" in self._findings(_report(synthetic={**base, "played": False}))
        assert "fail" in self._findings(_report(synthetic={**base, "supportsPerBlockDsp": True}))
        assert "fail" in self._findings(_report(synthetic={**base, "warmClips": 0}))
        assert "fail" in self._findings(_report(synthetic={**base, "peakRms": 0.0001}))
        # A clip filled wrongly: chunks written at offset 0 leave one of seven
        # chunks of a steady tone (RMS falls to about 0.38x), a lost final 1,884
        # of 26,460 frames moves it by 3.6%, and a buffer cut to the last chunk
        # keeps the level but not the length.
        assert "fail" in self._findings(_report(synthetic={**base, "clipRms": 0.2748 * 0.38}))
        assert "fail" in self._findings(_report(synthetic={**base, "clipRms": 0.2748 * 0.964}))
        assert "fail" in self._findings(_report(synthetic={**base, "clipSeconds": 4096 / 44100}))
        assert "fail" in self._findings(_report(synthetic={**base, "clipRms": 0.0}))
        assert "fail" in self._findings(_report(synthetic={**base, "expectedRms": None}))
        assert "fail" in self._findings(
            _report(synthetic={**base, "expectedSeconds": float("nan")})
        )
        # Within the band: resampling may move the level and length slightly.
        assert "fail" not in self._findings(
            _report(
                synthetic={
                    **base,
                    "clipRms": 0.2748 * 1.008,
                    "clipSeconds": 0.6 * 0.995,
                }
            )
        )
        assert "fail" in self._findings(_report(synthetic=None))
        assert "fail" in self._findings(
            _report(events=[], contexts=[], processors=0, worklets=0, synthetic=None)
        )


class BrowserDiscoveryTests(unittest.TestCase):
    def setUp(self) -> None:
        directory = tempfile.TemporaryDirectory(prefix="dxaudio browser args ")
        self.addCleanup(directory.cleanup)
        self.root_temp = directory.name

    def test_override_must_exist(self) -> None:
        message = _expect_drive_failure(lambda: webgl_drive.find_browser("/missing/browser"))
        assert "does not exist" in message

    def test_override_returns_the_path(self) -> None:
        directory = tempfile.TemporaryDirectory(prefix="dxaudio browser ")
        self.addCleanup(directory.cleanup)
        browser = Path(directory.name) / "browser.sh"
        browser.write_text("#!/bin/sh\n", encoding="utf-8")
        browser.chmod(0o755)
        assert webgl_drive.find_browser(str(browser)) == str(browser)

    def test_launch_arguments_keep_the_lane_flags(self) -> None:
        arguments = webgl_drive.browser_arguments(
            9222, Path(self.root_temp) / "profile", "http://127.0.0.1:8000/index.html"
        )
        assert "--headless=new" in arguments
        assert "--autoplay-policy=no-user-gesture-required" in arguments
        assert "--remote-debugging-port=9222" in arguments
        assert arguments[-1] == "http://127.0.0.1:8000/index.html"


class CdpRoundTripTests(unittest.TestCase):
    """Speaks the DevTools websocket by hand to prove the client's framing."""

    def setUp(self) -> None:
        self.server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
        self.server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
        self.server.bind(("127.0.0.1", 0))
        self.server.listen(1)
        self.port = int(self.server.getsockname()[1])
        self.pong_seen = threading.Event()
        thread = threading.Thread(target=self._serve, daemon=True)
        thread.start()
        self.addCleanup(self.server.close)
        self.addCleanup(thread.join, 2)

    def _read_exact(self, connection: socket.socket, count: int) -> bytes:
        data = b""
        while len(data) < count:
            chunk = connection.recv(count - len(data))
            if not chunk:
                break
            data += chunk
        return data

    def _read_frame(self, connection: socket.socket) -> tuple[int, bytes]:
        header = self._read_exact(connection, 2)
        if len(header) != 2:
            raise ConnectionError("the DevTools client closed during a frame")
        length = header[1] & 0x7F
        mask = b""
        if header[1] & 0x80:
            mask = self._read_exact(connection, 4)
        payload = self._read_exact(connection, length)
        if mask:
            payload = bytes(byte ^ mask[index % 4] for index, byte in enumerate(payload))
        return header[0] & 0x0F, payload

    def _text_frame(self, text: str) -> bytes:
        payload = text.encode("utf-8")
        return bytes([0x81, len(payload)]) + payload

    def _serve(self) -> None:
        connection: socket.socket | None = None
        try:
            connection, _ = self.server.accept()
            data = b""
            while b"\r\n\r\n" not in data:
                chunk = connection.recv(4096)
                if not chunk:
                    return
                data += chunk
            headers: dict[str, str] = {}
            for line in data.decode("ascii", errors="replace").split("\r\n")[1:]:
                name, separator, value = line.partition(":")
                if separator:
                    headers[name.strip().lower()] = value.strip()
            key = headers.get("sec-websocket-key", "")
            accept = base64.b64encode(
                hashlib.sha1((key + webgl_drive.WEBSOCKET_GUID).encode("ascii")).digest()  # noqa: S324 - RFC 6455 mandates SHA-1.
            ).decode("ascii")
            response = (
                "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\n"
                f"Connection: Upgrade\r\nSec-WebSocket-Accept: {accept}\r\n\r\n"
            )
            connection.sendall(response.encode("ascii"))
            connection.sendall(bytes([0x89, 4]) + b"ping")
            while True:
                opcode, payload = self._read_frame(connection)
                if opcode == 0x8:
                    break
                if opcode == 0xA:
                    self.pong_seen.set()
                    continue
                if opcode == 0x1:
                    message = json.loads(payload.decode("utf-8"))
                    reply = json.dumps(
                        {
                            "id": message["id"],
                            "result": {"result": {"type": "integer", "value": 2}},
                        }
                    )
                    connection.sendall(self._text_frame(reply))
        except OSError:
            return
        finally:
            if connection is not None:
                connection.close()

    def test_call_answers_one_id_and_pongs_the_ping(self) -> None:
        connection = webgl_drive.CdpConnection("127.0.0.1", self.port, "/devtools/page/1")
        self.addCleanup(connection.close)
        assert connection.evaluate("1+1") == 2
        assert self.pong_seen.wait(timeout=2), "the client never ponged the ping"


class DrumParityTests(unittest.TestCase):
    def setUp(self) -> None:
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.build = Path(folder.name)
        self.native = struct.pack("<f", 0.25) * 96_000
        self.capture: dict[str, dict[str, object]] = {}
        for preset in ("tight", "open"):
            (self.build / f"{preset}.f32").write_bytes(self.native)
            for route in ("baked", "bridge"):
                self.capture[f"{preset}-{route}"] = {
                    "rate": 48_000,
                    "channels": 1,
                    "starts": 1,
                    "pcm": base64.b64encode(self.native).decode("ascii"),
                }

    def check(self) -> list[webgl_drive.Finding]:
        return webgl_drive.compare_drum_buffers({"drums": self.capture}, self.build)

    def test_shim_distinguishes_unity_resume_from_a_second_play(self) -> None:
        node = shutil.which("node")
        assert node is not None, "Node.js is required for the Web Audio shim test"
        subprocess.run([node, str(TESTS_DIR / "test_webgl_shim.cjs")], timeout=15, check=True)

    def test_every_sample_including_last_is_checked_against_native(self) -> None:
        for key, error in (("tight-baked", 2**-20), ("open-bridge", 2**-19)):
            data = self.native[:-4] + struct.pack("<f", 0.25 + error)
            self.capture[key]["pcm"] = base64.b64encode(data).decode("ascii")
        results = self.check()
        assert len(results) == 4
        errors = [finding.message for finding in results if finding.severity == "fail"]
        assert len(errors) == 1
        assert "open-bridge" in errors[0]
        assert "95999" in errors[0]
        assert all("pcm" not in entry for entry in self.capture.values())

    def test_bad_buffers_fail_independently(self) -> None:
        for bad in (
            self.native[4:],
            self.native + bytes(4),
            bytes(len(self.native)),
            self.native[:-4] + struct.pack("<f", float("nan")),
            self.native[:-4] + struct.pack("<f", float("inf")),
        ):
            with self.subTest(length=len(bad)):
                entry: dict[str, object] = {
                    "pcm": base64.b64encode(bad).decode("ascii"),
                    "starts": 1,
                    "rate": 48_000,
                    "channels": 1,
                }
                self.capture = {"tight-bridge": entry}
                assert sum(line.severity == "fail" for line in self.check()) == 4

    def test_missing_duplicate_stereo_and_wrong_rate_fail(self) -> None:
        del self.capture["tight-baked"]
        self.capture["tight-bridge"]["starts"] = 2
        self.capture["open-baked"]["channels"] = 2
        self.capture["open-bridge"]["rate"] = 44_100
        assert sum(line.severity == "fail" for line in self.check()) == 4

    def test_malformed_start_counts_channels_rates_and_pcm_fail(self) -> None:
        self.capture["tight-baked"]["starts"] = True
        self.capture["tight-bridge"]["channels"] = True
        self.capture["open-baked"]["rate"] = "48000"
        self.capture["open-bridge"]["pcm"] = "!" * len(base64.b64encode(self.native))
        assert sum(line.severity == "fail" for line in self.check()) == 4
        assert all("pcm" not in entry for entry in self.capture.values())

    def test_bad_native_buffers_fail_both_presets(self) -> None:
        (self.build / "tight.f32").unlink()
        (self.build / "open.f32").write_bytes(self.native[:-4] + struct.pack("<f", float("nan")))
        assert sum(line.severity == "fail" for line in self.check()) >= 2


class FakeBrowserDriveTests(unittest.TestCase):
    """Drives the whole harness against a fake Chromium over real sockets."""

    def setUp(self) -> None:
        if os.name == "nt":
            self.skipTest("the fake browser needs a POSIX executable script")
        directory = tempfile.TemporaryDirectory(prefix="dxaudio webgl fake ")
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        build = self.root / "build"
        build.mkdir()
        (build / "index.html").write_text(INDEX_HTML, encoding="utf-8")
        (build / "Build").mkdir()
        (build / "Build" / "smoke.wasm").write_bytes(b"wasm")
        (build / "Build" / "smoke.data").write_bytes(b"data")
        self.build = build
        for preset in ("tight", "open"):
            (build / f"{preset}.f32").write_bytes(struct.pack("<f", 0.25) * 96_000)
        self.browser = self.root / "fake-browser.py"
        self.browser.write_text(FAKE_BROWSER, encoding="utf-8")
        self.browser.chmod(0o755)

    def _run(self, control: str, timeout_seconds: float, redact: Callable[[str], str] = str) -> int:
        with patch.dict(os.environ, {"FAKE_CDP_CONTROL": control}):
            return webgl_drive.run_drive(
                webgl_drive.DriveOptions(
                    build_dir=self.build,
                    report_dir=self.root / "report",
                    browser=str(self.browser),
                    port=0,
                    cdp_port=0,
                    timeout_seconds=timeout_seconds,
                    redact=redact,
                )
            )

    def test_browser_exit_during_startup_identifies_the_exit_code(self) -> None:
        message = _expect_drive_failure(lambda: self._run("exit-at-start", 30.0))
        assert "exited with code 9 before exposing a page" in message, message

    def test_an_older_player_without_drum_starts_fails(self) -> None:
        message = _expect_drive_failure(lambda: self._run("no-drums", 30.0))
        assert "tight-baked" in message

    def test_ok_report_passes_and_keeps_the_build_pristine(self) -> None:
        status = self._run("ok", 30.0)
        assert status == 0
        assert 'src="shim.js"' not in (self.build / "index.html").read_text(encoding="utf-8")
        serve = self.root / "report" / "webgl-serve" / "index.html"
        assert 'src="shim.js"' in serve.read_text(encoding="utf-8")
        report = json.loads(
            (self.root / "report" / "webgl-drive-report.json").read_text(encoding="utf-8")
        )
        assert report["done"] is True
        assert report["bridgeRender"][0]["name"] == "fake"

    def test_a_click_in_the_rendered_bridge_fails(self) -> None:
        message = _expect_drive_failure(lambda: self._run("bridge-click", 30.0))
        assert "clicked after hide at 1.10 s: -9.6 dBFS" in message, message
        assert "\n" not in message, message

    def test_a_report_without_the_live_phases_fails(self) -> None:
        message = _expect_drive_failure(lambda: self._run("no-live", 30.0))
        assert message.splitlines() == [
            "the WebGL smoke player never entered the live-control phase",
            "the WebGL smoke player never entered the visibility phase",
        ], message

    def test_silent_output_fails(self) -> None:
        message = _expect_drive_failure(lambda: self._run("silent", 30.0))
        assert "silent" in message

    def test_shaped_audio_outside_the_band_fails(self) -> None:
        message = _expect_drive_failure(lambda: self._run("shaped-ran", 30.0))
        assert "outside the inert band" in message

    def test_played_markers_are_required(self) -> None:
        message = _expect_drive_failure(lambda: self._run("no-played", 30.0))
        assert "did not confirm both cues" in message, message

    def test_a_late_report_keeps_the_stall_and_the_missing_cue(self) -> None:
        def redact(text: str) -> str:
            return text.replace("shaped", "[masked]")

        with patch("builtins.print") as log:
            message = _expect_drive_failure(lambda: self._run("late-no-played", 1.0, redact))
        output = str(log.call_args_list)
        assert "done marker" not in output, output
        assert "did not confirm both cues" not in output, output
        assert "done marker" in message, message
        assert "did not confirm both cues" in message, message
        assert "shaped" not in message, message
        assert "[masked]: False" in message, message
        report_path = self.root / "report" / "webgl-drive-report.json"
        report = json.loads(report_path.read_text(encoding="utf-8"))
        assert report["played"] == {"dry": True, "shaped": False}

    def test_live_summary_and_error_use_both_timing_sources(self) -> None:
        for mode in ("bridge-max", "shim-max", "missing-lead"):
            with self.subTest(mode=mode), patch("builtins.print") as log:
                message = _expect_drive_failure(partial(self._run, mode, 30.0))
                output = str(log.call_args_list)
                assert "2 underrun(s)" in output, output
                assert "recorded 2 underrun(s)" in message, message
                if mode == "missing-lead":
                    assert "max lead unavailable" in output, output
                    assert "omitted a finite lead" in message, message
                else:
                    assert "max lead 165.0 ms" in output, output
                    assert "lead (165.0 ms) is outside" in message, message

    def test_a_hung_smoke_times_out_but_keeps_its_report(self) -> None:
        message = _expect_drive_failure(lambda: self._run("no-done", 3.0))
        assert "done marker" in message
        report_path = self.root / "report" / "webgl-drive-report.json"
        report = json.loads(report_path.read_text(encoding="utf-8"))
        assert report["done"] is False

    def test_a_timeout_names_a_malformed_report_and_masks_browser_errors(self) -> None:
        def redact(text: str) -> str:
            return text.replace("private-click-value", "[masked]")

        with patch("builtins.print") as log:
            message = _expect_drive_failure(lambda: self._run("bad-report", 1.0, redact))
        output = str(log.call_args_list)
        assert "done marker" in message, message
        assert "report was not valid JSON" in message, message
        assert "never installed" not in message, message
        assert "private-click-value" not in output, output
        assert "[masked]" in output, output

    def test_a_missing_shim_times_out_without_a_report(self) -> None:
        message = _expect_drive_failure(lambda: self._run("no-shim", 3.0))
        assert "never installed window.__audioReport" in message
        assert not (self.root / "report" / "webgl-drive-report.json").exists()


FAKE_BROWSER = r"""#!/usr/bin/env python3
import base64, hashlib, json, os, socket, struct, sys, threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

args = sys.argv[1:]

def value(flag):
    for index, item in enumerate(args):
        if item == flag:
            return args[index + 1] if index + 1 < len(args) else ""
        if item.startswith(flag + "="):
            return item[len(flag) + 1:]
    return ""

port = int(value("--remote-debugging-port") or "0")
control = os.environ.get("FAKE_CDP_CONTROL", "ok")
if control == "exit-at-start":
    sys.exit(9)

def block(kind, rms, when, duration=0.4):
    return {"kind": kind, "when": when, "rms": rms, "duration": duration, "channels": 2}

ok_events = [
    block("start", 0.3530, 0.5),
    block("start", 0.3545, 0.9),
    block("start", 0.1760, 1.4),
    block("start", 0.1780, 1.8),
]
REPORTS = {
    "ok": {
        "started": 4, "underruns": 0, "rms": 0.3545, "events": ok_events,
        "played": {"dry": True, "shaped": True}, "done": True, "errors": [],
    },
    "silent": {
        "started": 4, "underruns": 0, "rms": 0.0,
        "events": [block("start", 0.0, 0.5), block("start", 0.0, 0.9)],
        "played": {"dry": True, "shaped": True}, "done": True, "errors": [],
    },
    "shaped-ran": {
        "started": 4, "underruns": 0, "rms": 0.9800,
        "events": [
            block("start", 0.3530, 0.5),
            block("start", 0.3545, 0.9),
            block("start", 0.9500, 1.4),
            block("start", 0.9800, 1.8),
        ],
        "played": {"dry": True, "shaped": True}, "done": True, "errors": [],
    },
    "no-played": {
        "started": 4, "underruns": 0, "rms": 0.3545, "events": ok_events,
        "played": {"dry": True, "shaped": False}, "done": True, "errors": [],
    },
    "no-done": {
        "started": 0, "underruns": 0, "rms": 0.0, "events": [],
        "played": {"dry": False, "shaped": False}, "done": False, "errors": [],
    },
}
# The final read can see a report that was not ready on any done poll.
report = REPORTS["no-played"] if control == "late-no-played" else REPORTS.get(control, REPORTS["ok"])
report["live"] = {
    "ok": True, "option": "B", "started": 240, "peakRms": 0.53, "durationSeconds": 3.1,
    "underruns": 0, "reportedUnderruns": 0, "maxLeadMs": 110, "reportedLeadMs": 110,
    "preChangeRms": 0.14, "postChangeRms": 0.53, "paramLatencyMs": 18, "p95CpuMs": 0.4,
}
report["visibility"] = {
    "ok": True, "mode": "cdp-tab", "hideCount": 1, "showCount": 1, "preHideAudioAfterShow": 0,
    "pushedWhileHidden": 0, "resumeLatencyMs": 42, "postShowRms": 0.45, "underrunsDelta": 0,
}
if control == "shim-max":
    report["live"].update(underruns=2, maxLeadMs=165)
if control in ("bridge-max", "missing-lead"):
    report["live"].update(reportedUnderruns=2, reportedLeadMs=165)
if control == "missing-lead":
    del report["live"]["reportedLeadMs"]
if control == "no-live":
    del report["live"], report["visibility"]
if control in ("ok", "no-live", "bridge-click", "bridge-max", "shim-max", "missing-lead"):
    pcm = base64.b64encode(struct.pack("<f", 0.25) * 96_000).decode("ascii")
    report["drums"] = {
        key: {"starts": 1, "channels": 1, "rate": 48000, "pcm": pcm}
        for key in ("tight-baked", "tight-bridge", "open-baked", "open-bridge")
    }

class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path == "/json/list":
            body = json.dumps([
                {
                    "type": "page",
                    "url": "http://127.0.0.1:1/index.html",
                    "webSocketDebuggerUrl": "ws://127.0.0.1:%d/devtools/page/1" % ws_port,
                }
            ]).encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "application/json")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        else:
            self.send_response(404)
            self.send_header("Content-Length", "0")
            self.end_headers()

    def log_message(self, fmt, *fmt_args):
        pass

def recv_exact(connection, count):
    data = b""
    while len(data) < count:
        chunk = connection.recv(count - len(data))
        if not chunk:
            break
        data += chunk
    return data

ws_server = socket.socket(socket.AF_INET, socket.SOCK_STREAM)
ws_server.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1)
ws_server.bind(("127.0.0.1", 0))
ws_server.listen(1)
ws_port = ws_server.getsockname()[1]

def handle_ws():
    connection, _ = ws_server.accept()
    data = b""
    while b"\r\n\r\n" not in data:
        chunk = connection.recv(4096)
        if not chunk:
            return
        data += chunk
    headers = {}
    for line in data.decode("ascii", errors="replace").split("\r\n")[1:]:
        name, sep, val = line.partition(":")
        if sep:
            headers[name.strip().lower()] = val.strip()
    key = headers.get("sec-websocket-key", "")
    accept = base64.b64encode(
        hashlib.sha1((key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11").encode("ascii")).digest()
    ).decode("ascii")
    connection.sendall(
        (
            "HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\n"
            "Connection: Upgrade\r\nSec-WebSocket-Accept: %s\r\n\r\n" % accept
        ).encode("ascii")
    )
    probes = 0

    def read_frame():
        first = b""
        while len(first) < 2:
            chunk = connection.recv(2 - len(first))
            if not chunk:
                return None, b""
            first += chunk
        masked = bool(first[1] & 0x80)
        length = first[1] & 0x7F
        extra = length
        if length == 126:
            extra = struct.unpack(">H", recv_exact(connection, 2))[0]
        elif length == 127:
            extra = struct.unpack(">Q", recv_exact(connection, 8))[0]
        mask = recv_exact(connection, 4) if masked else b""
        payload = recv_exact(connection, extra)
        if masked:
            payload = bytes(b ^ mask[i % 4] for i, b in enumerate(payload))
        return first[0] & 0x0F, payload

    def send_text(text):
        payload = text.encode("utf-8")
        header = bytes([0x81])
        if len(payload) < 126:
            header += bytes([len(payload)])
        elif len(payload) < 65536:
            header += bytes([126]) + struct.pack(">H", len(payload))
        else:
            header += bytes([127]) + struct.pack(">Q", len(payload))
        connection.sendall(header + payload)

    while True:
        opcode, payload = read_frame()
        if opcode is None or opcode == 8:
            break
        if opcode != 1:
            continue
        try:
            message = json.loads(payload.decode("utf-8"))
        except ValueError:
            continue
        method = message.get("method", "")
        params = message.get("params") or {}
        expression = str(params.get("expression", ""))
        if control == "bad-report" and method == "Input.dispatchMouseEvent":
            send_text(json.dumps({"id": message.get("id"), "error": "private-click-value"}))
            continue
        if "__renderBridge(" in expression:
            step = -9.6 if control == "bridge-click" else -54.8
            hide = {"name": "hide", "time": 1.1, "stepDbfs": step, "hiddenRms": 0.0}
            value_out = [{"name": "fake", "underruns": 0, "playingRms": 0.25, "events": [hide]}]
        elif "document.readyState" in expression:
            value_out = "complete"
        elif "JSON.stringify" in expression:
            value_out = None if control == "no-shim" else json.dumps(report)
            if control == "bad-report":
                value_out = "{"
        elif method == "Runtime.evaluate":
            probes += 1
            value_out = control not in ("no-done", "no-shim", "late-no-played", "bad-report") and probes >= 3
        else:
            value_out = None
        send_text(
            json.dumps(
                {"id": message.get("id"), "result": {"result": {"type": "json", "value": value_out}}}
            )
        )

threading.Thread(target=handle_ws, daemon=True).start()
ThreadingHTTPServer(("127.0.0.1", port), Handler).serve_forever()
"""

if __name__ == "__main__":
    unittest.main()
