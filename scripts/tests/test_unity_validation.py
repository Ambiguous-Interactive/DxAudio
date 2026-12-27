#!/usr/bin/env python3
"""Unity validation port contract tests (issue #120)."""

from __future__ import annotations

import argparse
import contextlib
import hashlib
import io
import json
import os
import re
import shutil
import signal
import struct
import subprocess
import sys
import tempfile
import time
import unittest
import zlib
from pathlib import Path
from typing import TYPE_CHECKING
from unittest.mock import Mock, patch

if TYPE_CHECKING:
    from collections.abc import Callable, Sequence

TESTS_DIR = Path(__file__).resolve().parent
REPO_ROOT = TESTS_DIR.parent.parent
sys.path.insert(0, str(REPO_ROOT / "scripts" / "unity"))
sys.dont_write_bytecode = True

import doc_examples  # noqa: E402 - the repository module is imported after its path is added.
import editor_workers  # noqa: E402 - the repository module is imported after its path is added.
import unity_validation as validation  # noqa: E402 - the repository module is imported after its path is added.


def _expect_validation_failure(body: Callable[[], object], message: str = "") -> None:
    try:
        body()
    except validation.ValidationFailure as error:
        detail = str(error)
    else:
        raise AssertionError("expected ValidationFailure")
    assert message in detail, detail


def _nunit(
    *,
    result: str = "Passed",
    passed: int = 2,
    total: int = 2,
    failed: int = 0,
    skipped: int = 0,
    cases: str = "",
    suites: str = "",
) -> str:
    body = cases or (
        '<test-case fullname="Case.One" result="Passed" duration="1.000"/>'
        '<test-case fullname="Case.Two" result="Passed" duration="2.000"/>'
    )
    return (
        f'<test-run result="{result}" passed="{passed}" total="{total}" '
        f'failed="{failed}" skipped="{skipped}" inconclusive="0">'
        f'<test-suite type="TestFixture" fullname="Fixture" duration="3.000">'
        f"{body}</test-suite>{suites}</test-run>"
    )


class RunNameTests(unittest.TestCase):
    def test_empty_label_keeps_the_version(self) -> None:
        assert validation.run_name("6000.5.2f1", "") == "6000.5.2f1"
        assert validation.run_name("6000.5.2f1", "   ") == "6000.5.2f1"

    def test_label_is_appended_and_validated(self) -> None:
        assert validation.run_name("6000.5.2f1", "no-integration") == "6000.5.2f1-no-integration"
        _expect_validation_failure(lambda: validation.run_name("6000.5.2f1", "bad label"))


class PairedAllocationTests(unittest.TestCase):
    def test_each_assigned_probe_must_pass_once_in_its_project(self) -> None:
        def check(group: str, rows: list[str]) -> None:
            root = validation.parse_nunit_result_from_text(_nunit(cases="".join(rows)))
            validation.check_paired_probes(root, group)

        def reject(group: str, rows: list[str]) -> None:
            _expect_validation_failure(lambda: check(group, rows))

        for label, (_, counts) in validation.PAIRED_PROBES.items():
            cases = [
                f'<test-case methodname="{method}" fullname="{method}({index})" result="Passed"/>'
                for method, count in counts.items()
                for index in range(count)
            ]

            with self.subTest(project=label):
                check(label, cases)
                other = "integration" if label == "no-integration" else "no-integration"
                reject(other, cases)
                for replacement in (
                    "",
                    cases[1],
                    cases[0].replace("Passed", "Skipped"),
                ):
                    reject(label, [replacement, *cases[1:]])

    def test_each_count_matches_the_cases_in_the_test_sources(self) -> None:
        # A new case fails the licensed run when nobody raises its count, so compare them here.
        sources = "\n".join(
            path.read_text(encoding="utf-8")
            for path in sorted((REPO_ROOT / "Tests" / "Editor" / "Unity").glob("*.cs"))
        )
        for label, (_, counts) in validation.PAIRED_PROBES.items():
            for method, count in counts.items():
                with self.subTest(project=label, method=method):
                    found = re.findall(
                        rf"((?:^ *\[.*\]\n)+) *public void {method}\(", sources, re.MULTILINE
                    )
                    assert len(found) == 1, f"{method} must have one definition, not {len(found)}"
                    cases = len(re.findall(r"^ *\[Test(?:Case\(.*)?\]$", found[0], re.MULTILINE))
                    assert cases == count, f"{method} has {cases} cases, but {label} needs {count}"


class RedactionTests(unittest.TestCase):
    def test_redacts_every_credential_shape_and_control_byte(self) -> None:
        text = (
            "serial SECRET-SERIAL and password p@ss\n"
            "Authorization: Bearer abcdef1234567890\n"
            "Authorization: Basic c2VjcmV0OnBhc3M=\n"
            '<License id="FAKE-LICENSE">\n'
            "-----BEGIN PRIVATE KEY-----\nQmFzZTY0U2VjcmV0\n-----END PRIVATE KEY-----\n"
            "ghp_fakefakefakefake12345678 and AKIA0000FAKE0000FAKE\n"
            "control\x01byte"
        )
        environment = {
            "UNITY_SERIAL": "SECRET-SERIAL",
            "UNITY_EMAIL": "email@example.com",
            "UNITY_PASSWORD": "p@ss",
        }
        with patch.dict(os.environ, environment, clear=False):
            redacted = validation.safe_report(text)
        for secret in (
            "SECRET-SERIAL",
            "p@ss",
            "abcdef1234567890",
            "c2VjcmV0OnBhc3M",
            "FAKE-LICENSE",
            "QmFzZTY0U2VjcmV0",
            "ghp_fakefakefakefake12345678",
            "AKIA0000FAKE0000FAKE",
        ):
            assert secret not in redacted
        assert "[REDACTED]" in redacted
        assert "\x01" not in redacted
        assert "control?byte" in redacted


class GraphCanvasCaptureTests(unittest.TestCase):
    def test_manual_check_rejects_stale_sources_swapped_images_and_incomplete_receipts(
        self,
    ) -> None:
        with (
            tempfile.TemporaryDirectory() as directory,
            patch.object(validation, "MANUAL_SOURCES", ("Editor/Studio.cs",)),
            patch.object(validation, "MANUAL_DIMENSIONS", (2, 2)),
        ):
            root = Path(directory)
            canvas = root / "graph-canvas"
            self.write_capture(canvas, "a" * 40, 4.0)
            report = json.loads((canvas / "report.json").read_text(encoding="utf-8"))
            window = root / "Editor/Studio.cs"
            window.parent.mkdir()
            window.write_text("original", encoding="utf-8")
            sources = {"Editor/Studio.cs": hashlib.sha256(window.read_bytes()).hexdigest()}
            validation.record_manual_captures(root, canvas, report, sources)
            images = root / "Documentation~/images"
            shutil.copytree(canvas / "manual", images)
            cue = images / "cue-authoring.png"
            graph = images / "dsp-graph.png"
            manifest = images / "capture-manifest.json"
            original = manifest.read_bytes()
            args = ["check-manual-captures", "--package-root", directory]

            def reject(message: str) -> None:
                with contextlib.redirect_stderr(io.StringIO()) as stderr:
                    assert validation.main(args) == 1
                assert message in stderr.getvalue(), stderr.getvalue()

            assert validation.main(args) == 0
            window.write_text("new layout", encoding="utf-8")
            reject("Studio.cs")
            window.write_text("original", encoding="utf-8")
            cue.write_bytes(graph.read_bytes())
            reject("cue-authoring.png")
            shutil.copyfile(canvas / cue.name, cue)
            for field in ("schema", "sources", "provenance", "sha256", "captures"):
                receipt = json.loads(original)
                del receipt[field]
                manifest.write_text(json.dumps(receipt), encoding="utf-8")
                reject("capture-manifest.json")
            for schema in (True, 1.0, "1", 2):
                receipt = json.loads(original)
                receipt["schema"] = schema
                manifest.write_text(json.dumps(receipt), encoding="utf-8")
                reject("schema")
            for section, key, value in (
                ("provenance", "revision", "not a sha"),
                ("provenance", "graphicsApi", "Null"),
                ("provenance", "unity", "unknown"),
                ("provenance", "skin", "unknown"),
                ("provenance", "capturedAt", "not a date"),
                ("captures", "cue-authoring", [1, 2]),
                ("sources", "bogus", "a" * 64),
            ):
                receipt = json.loads(original)
                receipt[section][key] = value
                manifest.write_text(json.dumps(receipt), encoding="utf-8")
                reject("capture-manifest.json")
            manifest.write_bytes(original)
            assert validation.main(args) == 0
            graph.unlink()
            reject("dsp-graph.png")

    def test_manual_capture_uses_the_rendered_files_and_window_sources(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            canvas = root / "graph-canvas"
            self.write_capture(canvas, "a" * 40, 4.0)
            report = json.loads((canvas / "report.json").read_text(encoding="utf-8"))
            with patch.object(validation, "MANUAL_SOURCES", ("Editor/Studio.cs",)):
                window = root / "Editor/Studio.cs"
                window.parent.mkdir()
                window.write_text("reviewed layout", encoding="utf-8")
                sources = {"Editor/Studio.cs": hashlib.sha256(window.read_bytes()).hexdigest()}
                window.write_text("edited during capture", encoding="utf-8")
                _expect_validation_failure(
                    lambda: validation.record_manual_captures(root, canvas, report, sources)
                )
                assert not (canvas / "manual/capture-manifest.json").exists()
                window.write_text("reviewed layout", encoding="utf-8")
                validation.record_manual_captures(root, canvas, report, sources)
                images = canvas / "manual"
                manifest = json.loads(
                    (images / "capture-manifest.json").read_text(encoding="utf-8")
                )
                assert manifest["provenance"]["revision"] == "a" * 40
                assert manifest["captures"] == {
                    "cue-authoring": [2, 2],
                    "dsp-graph": [2, 2],
                }
                assert (images / "dsp-graph.png").read_bytes() == (
                    canvas / "overview.png"
                ).read_bytes()
                assert manifest["sources"] == sources
                assert len(manifest["sha256"]["cue-authoring.png"]) == 64
                (canvas / "cue-authoring.png").write_bytes(b"truncated")
                _expect_validation_failure(
                    lambda: validation.record_manual_captures(root, canvas, report, sources)
                )

    @staticmethod
    def write_studio(path: Path) -> str:
        rows = ["image,control,left,top,right,bottom"]
        # A compact layout wraps after three cards. The problem view scrolls
        # past the heading. Adjacent cards share an edge without overlapping.
        for index, (image, (width, height)) in enumerate(validation.STUDIO_VIEWS.items()):
            pixels = bytes((0, index)) + bytes(height * (1 + 3 * width) - 2)
            GraphCanvasCaptureTests.write_png(path / image, width, height, pixels)
            wide = width >= 1280
            columns = 5 if wide else 3
            top = -620 if image == "problems.png" else 42
            fields = top + (155 if wide else 251)
            settings_bottom = fields + (347 if wide else 670)
            bottom = settings_bottom + (33 if wide else 330)
            # Settings stack on small screens. The transport and findings
            # drop below both panels, keeping room for the finding actions.
            x, y = (910, top + 53) if wide else (241, settings_bottom + 15)
            boxes = {
                "viewport": (224, 42, width - 13, height),
                "horizontal": (224, 42, 224, 42),
                "content": (224, top, width - 13, bottom),
                "search": (91, 8, 261, 34),
                "toolbar-Create...": (11, 8, 79, 33),
                "tabs": (270, 8, 488, 34),
                "toolbar-SFX": (272, 10, 316, 32),
                "toolbar-Music": (316, 10, 370, 32),
                "toolbar-Ducks": (370, 10, 426, 32),
                "toolbar-Effects": (426, 10, 486, 32),
                "toolbar-Refresh": (491, 8, 555, 33),
                "studio-jump": (561, 8, 669, 33),
                "studio-title": (242, top + 12, 392, top + 45),
                "settings": (241, fields, 893 if wide else 650, settings_bottom),
                "studio-play": (x, y, x + 269, y + 44),
                "studio-next": (x + 185, y + 55, x + 257, y + 77),
                "studio-problem-count": (x, y + 95, x + 269, y + 118),
                "studio-problems": (x, y + 85, x + 269, y + 213),
            }
            for index in range(5):
                left = 241 + 129 * (index % columns)
                y = top + 53 + 96 * (index // columns)
                boxes[f"take-{index}"] = (left, y, left + 129, y + 96)
            rows.extend(
                f"{image},{key},{lft},{y0},{right},{y1}"
                for key, (lft, y0, right, y1) in boxes.items()
            )
        raw = "\n".join(rows) + "\n"
        (path / "studio-bounds.csv").write_text(raw, encoding="utf-8-sig")
        return raw

    @staticmethod
    def reject_comparison(before: Path, after: Path, message: str) -> None:
        with contextlib.redirect_stderr(io.StringIO()) as stderr:
            assert (
                validation.main(
                    [
                        "compare-graph-canvas",
                        "--before",
                        str(before),
                        "--after",
                        str(after),
                    ]
                )
                == 1
            )
        assert message in stderr.getvalue(), stderr.getvalue()

    @staticmethod
    def write_monitor(path: Path, *, record: bool = True) -> None:
        for name, color in (
            ("monitor", 1),
            ("monitor-repeat", 1),
            ("monitor-scrub", 2),
            ("monitor-mix", 3),
        ):
            scanline = b"\0" + bytes([color]) * 4320
            GraphCanvasCaptureTests.write_png(path / (name + ".png"), 1440, 1080, scanline * 1080)

        frames: list[dict[str, object]] = []
        drops = [{"reason": name, "count": 1} for name in ("NotPlayable", "Throttled", "LoopLimit")]
        events = dict(zip((76, 90, 108), drops, strict=True))
        holds = [
            {"row": 1, "reason": "Dialogue", "id": 1},
            {"row": 2, "reason": "Pause", "id": 2},
        ]
        for index in range(201):
            voices = validation.expected_monitor_voices(index)
            decks: list[dict[str, object]] = []
            if index < 184:
                decks.append({"slot": 1, "track": "Cave", "fade": min(1, (184 - index) / 46)})
            if index > 138:
                decks.append({"slot": 2, "track": "Chase", "fade": min(1, (index - 138) / 46)})
            count = 0 if index < 60 else 2 if 144 <= index < 178 else 1
            frames.append(
                {
                    "seconds": index / 20,
                    "startsSegment": index == 0,
                    "drops": [events[index]] if index in events else [],
                    "decks": decks,
                    "voices": voices,
                    "hasDuckGain": True,
                    "duckGain": (1, 0.5, 0.35)[count],
                    "duckHolds": holds[:count],
                    "omittedDuckHolds": 0,
                }
            )
        capture = {
            "version": 1,
            "cursor": 162,
            "voiceSlots": 16,
            "silencedReasons": ["Throttled"],
            "dropTotals": drops,
            "frames": frames,
        }
        (path / "monitor.json").write_text(json.dumps(capture), encoding="utf-8")
        if record:
            receipt = path / "report.json"
            report = json.loads(receipt.read_text(encoding="utf-8"))
            report["monitor"] = {
                f.name: hashlib.sha256(f.read_bytes()).hexdigest() for f in path.glob("monitor*")
            }
            receipt.write_text(json.dumps(report), encoding="utf-8")

    def test_comparison_requires_a_populated_repeatable_monitor(self) -> None:
        with (
            tempfile.TemporaryDirectory() as directory,
            contextlib.redirect_stdout(io.StringIO()),
        ):
            before = Path(directory) / "baseline"
            after = Path(directory) / "candidate"
            args = argparse.Namespace(before=before, after=after)
            self.write_capture(before, "a" * 40, 5.0)
            self.write_capture(after, "b" * 40, 3.0)
            self.write_studio(after)

            def reject(message: str) -> None:
                self.reject_comparison(before, after, message)

            reject("monitor.json")
            self.write_monitor(after)
            assert validation.compare_graph_canvas(args) == 0
            evidence = after / "monitor.json"
            original = evidence.read_text(encoding="utf-8")
            for old, new, message in (
                ('"cursor": 162', '"cursor": 161', "cursor"),
                (
                    '"silencedReasons": ["Throttled"]',
                    '"silencedReasons": []',
                    "silenced",
                ),
                ('"seconds": 3.5', '"seconds": 3.4', "frame 70"),
                ('"Land"', '"Hit"', "slot 6"),
                ('"High"', '"Medium"', "slot 6"),
                ('"Jump"', '"Strike"', "slot 11"),
                ('"held": true', '"held": false', "slot 1"),
                ('"paused": true', '"paused": false', "slot 4"),
                ('"duckGain": 0.35', '"duckGain": 0.5', "active ducks"),
                ('"duckGain": 0.35', '"duckGain": ' + "9" * 400, "Invalid Mix Monitor"),
                ('"Cave"', '"Chase"', "crossfade"),
            ):
                assert old in original
                evidence.write_text(original.replace(old, new), encoding="utf-8")
                reject(message)
            evidence.write_text("[" * 2000 + "]" * 2000, encoding="utf-8")
            reject("Invalid Mix Monitor")
            evidence.write_text(original, encoding="utf-8")
            mix = after / "monitor-mix.png"
            scrub = after / "monitor-scrub.png"
            repeat = after / "monitor-repeat.png"
            left, right = mix.read_bytes(), scrub.read_bytes()
            mix.write_bytes(right)
            scrub.write_bytes(left)
            reject("differ from the Monitor capture")
            scrub.write_bytes(right)
            # Only the metadata differs, even before the receipt records any hashes.
            chunk = self.png_chunk(b"tEXt", b"Label\0Mix")
            mix.write_bytes(right[:-12] + chunk + right[-12:])
            _expect_validation_failure(
                lambda: validation.monitor_capture_hashes(after), "scrubbing"
            )
            mix.unlink()
            reject("monitor-mix.png")
            self.write_png(mix, 1, 1, b"\0\x99\x88\x77")
            reject("dimensions")
            shutil.copyfile(scrub, mix)
            reject("scrubbing")
            shutil.copyfile(scrub, repeat)
            reject("repainting")

    def test_comparison_requires_visible_controls_and_every_studio_image(self) -> None:
        with (
            tempfile.TemporaryDirectory() as directory,
            contextlib.redirect_stdout(io.StringIO()),
        ):
            before = Path(directory) / "baseline"
            after = Path(directory) / "candidate"
            args = argparse.Namespace(before=before, after=after)
            size = validation.STUDIO_VIEWS["cue-authoring.png"]
            self.write_capture(before, "a" * 40, 5.0, size=size)
            self.write_capture(after, "b" * 40, 3.0, size=size)
            # The last graph frame can persist when switching to Studio.
            (after / "cue-authoring.png").rename(after / "shared-port.png")
            shutil.copyfile(after / "shared-port.png", after / "saved-layout.png")
            self.write_monitor(after)
            original = self.write_studio(after)
            assert validation.compare_graph_canvas(args) == 0
            (after / "saved-layout.png").unlink()
            bounds = after / "studio-bounds.csv"

            def reject(message: str) -> None:
                self.reject_comparison(before, after, message)

            bounds.unlink()
            reject("studio-bounds.csv")
            bounds.write_bytes(original.encode("utf-8") + b"\xff")
            reject("Invalid Studio capture")
            for old, new, message in (
                ("image,control", "image,kind", "header"),
                ("minimum.png", "unlisted.png", "unexpected"),
                ("narrow.png,settings", "narrow.png,take-0", "duplicate"),
                ("studio.png,studio-title,242,54,392,87\n", "", "studio-title"),
                ("filtered.png,search,91", "filtered.png,search,NaN", "search"),
                ("studio.png,search,91", "studio.png,search,?", "studio.png search"),
                (
                    "take-focus.png,content",
                    "take-focus.png,content,invalid",
                    "six columns",
                ),
                (
                    "cue-focus.png,horizontal,224,42,224,42",
                    "cue-focus.png,horizontal,224,42,1440,55",
                    "horizontal",
                ),
                (
                    "laptop.png,search,91,8,261,34",
                    "laptop.png,search,91,8,271,34",
                    "overlaps",
                ),
                (
                    "narrow.png,content,224,42,747",
                    "narrow.png,content,224,42,748",
                    "content",
                ),
                (
                    "minimum.png,studio-title,242,54,392",
                    "minimum.png,studio-title,242,54,391",
                    "studio-title",
                ),
                (
                    "minimum.png,take-4,370,191,499",
                    "minimum.png,take-4,368,191,499",
                    "overlaps",
                ),
                (
                    "studio.png,take-4,757,95,886,191",
                    "studio.png,take-4,757,96,886,192",
                    "one row",
                ),
                (
                    "cue-focus.png,studio-title,242,54,392,87",
                    "cue-focus.png,studio-title,245,54,395,87",
                    "studio-title moved",
                ),
                (
                    "problems.png,studio-title,242,-608,392,-575",
                    "problems.png,studio-title,242,-605,392,-572",
                    "studio-title moved",
                ),
                (
                    "problems.png,studio-jump,561,8,669,33",
                    "problems.png,studio-jump,565,8,673,33",
                    "studio-jump moved",
                ),
                (
                    "problems.png,content,224,-620,747,631",
                    "problems.png,content,224,-620,747,619",
                    "jump scroll",
                ),
                (
                    "problems.png,studio-problems,241,401,510,529",
                    "problems.png,studio-problems,241,401,760,529",
                    "studio-problems",
                ),
                (
                    "minimum.png,settings,241,293,650,963",
                    "minimum.png,settings,241,293,650,962",
                    "clipped settings",
                ),
                (
                    "laptop.png,settings,241,197,893,544",
                    "laptop.png,settings,241,197,893,543",
                    "clipped settings",
                ),
                (
                    "laptop.png,settings,241,197,893",
                    "laptop.png,settings,241,197,567",
                    "clipped settings",
                ),
                (
                    ",studio-problems,241,401,510,529",
                    ",studio-problems,241,401,510,473",
                    "clipped studio-problems",
                ),
                (
                    ",studio-problem-count,241,411,510,434",
                    ",studio-problem-count,241,466,510,489",
                    "actions",
                ),
                (
                    ",studio-play,241,978,510,1022",
                    ",studio-play,241,978,510,981",
                    "studio-play",
                ),
                (
                    "toolbar-Ducks,370,10,426",
                    "toolbar-Ducks,370,10,371",
                    "toolbar-Ducks",
                ),
                (
                    "minimum.png,toolbar-Music,316,10,370",
                    "minimum.png,toolbar-Music,316,10,368",
                    "compressed",
                ),
                (
                    "studio-alternate.png,studio-next,1095",
                    "studio-alternate.png,studio-next,1130",
                    "studio-next",
                ),
            ):
                assert old in original, old
                bounds.write_text(original.replace(old, new), encoding="utf-8")
                reject(message)
            bounds.write_text(original, encoding="utf-8")
            shutil.copyfile(after / "studio.png", after / "cue-focus.png")
            reject("cue-focus.png repeats studio.png")
            self.write_studio(after)
            for name in ("overview.png", "module.png", "shared-port.png"):
                shutil.copyfile(after / name, after / "cue-authoring.png")
                reject(f"cue-authoring.png repeats {name}")
            self.write_studio(after)
            (after / "minimum.png").unlink()
            reject("minimum.png")
            shutil.copyfile(after / "narrow.png", after / "minimum.png")
            reject("minimum.png")

    def test_requires_two_matched_captures_and_enforces_the_candidate_budget(
        self,
    ) -> None:
        with tempfile.TemporaryDirectory() as directory:
            before = Path(directory) / "baseline"
            after = Path(directory) / "candidate"
            args = argparse.Namespace(before=before, after=after)
            self.write_capture(before, "a" * 40, 5.0)

            def candidate(maximum: float, graphics: str = "Direct3D11") -> None:
                self.write_capture(after, "b" * 40, maximum, graphics)
                self.write_studio(after)
                self.write_monitor(after)

            candidate(4.0)
            with contextlib.redirect_stdout(io.StringIO()):
                assert validation.compare_graph_canvas(args) == 0
                candidate(4.01)
                _expect_validation_failure(
                    lambda: validation.compare_graph_canvas(args), "4 ms repaint"
                )
                candidate(3.0, graphics="Null")
                _expect_validation_failure(
                    lambda: validation.compare_graph_canvas(args), "without graphics"
                )
                candidate(3.0, graphics="Metal")
                _expect_validation_failure(
                    lambda: validation.compare_graph_canvas(args),
                    "differ in graphicsApi",
                )
                candidate(3.0)
                (after / "module.png").unlink()
                _expect_validation_failure(
                    lambda: validation.compare_graph_canvas(args), "module.png"
                )

    def test_rejects_a_png_with_only_a_header(self) -> None:
        with tempfile.TemporaryDirectory() as directory:
            before = Path(directory) / "baseline"
            after = Path(directory) / "candidate"
            self.write_capture(before, "a" * 40, 4.0)
            self.write_capture(after, "b" * 40, 3.0)
            self.write_studio(after)
            self.write_monitor(after)
            image = after / "module.png"
            image.write_bytes(image.read_bytes()[:24])
            _expect_validation_failure(
                lambda: validation.compare_graph_canvas(
                    argparse.Namespace(before=before, after=after)
                ),
                "module.png is missing a complete PNG header",
            )

    def test_omits_the_nographics_flag_for_capture(self) -> None:
        def editor(
            command: Sequence[str],
            environment: dict[str, str],
            log_path: Path,
            _observation_path: Path,
            _timeout: float,
            _stall: int,
            _grace: int,
            watch_tests: bool,
        ) -> validation.ProcessObservation:
            assert "-batchmode" in command
            assert "-nographics" not in command
            assert not watch_tests
            assert command[command.index("-executeMethod") + 1].endswith("GraphCanvasCapture.Run")
            project = Path(command[command.index("-projectPath") + 1])
            # A baseline may lack an API that this checkout's renderer calls, so each renders itself.
            staged = project / "Assets/Editor/GraphCanvasCapture.cs"
            assert staged.read_bytes() == (REPO_ROOT / validation.CAPTURE_RENDERER).read_bytes()
            assert (project / "Assets/DxAudioCaptureTheme.tss").is_file()
            for name in ("MixMonitorFixture.cs", "GraphSignalFixture.cs"):
                fixture = project / "DxAudio/Tests/Editor" / name
                assert (
                    fixture.read_bytes()
                    == (REPO_ROOT / ".net-tests/UnityValidation" / fixture.name).read_bytes()
                )
                assert fixture.with_suffix(".cs.meta").is_file()
            self.write_capture(
                Path(environment["DXAUDIO_CANVAS_CAPTURE"]),
                environment["DXAUDIO_CANVAS_REVISION"],
                3.0,
            )
            canvas = Path(environment["DXAUDIO_CANVAS_CAPTURE"])
            self.write_monitor(canvas, record=False)
            self.write_png(canvas / "signal-graph.png", 1440, 860, (b"\0" + b"x" * 4320) * 860)
            log_path.write_text("DxAudio graph canvas capture passed.\n", encoding="utf-8")
            return validation.ProcessObservation(
                origin="process-exit", raw_exit_code=0, exit_code=0
            )

        with (
            tempfile.TemporaryDirectory() as directory,
            patch.dict(
                os.environ,
                {
                    "RUNNER_TEMP": directory,
                    "UNITY_SERIAL": "capture-test",
                    "UNITY_EMAIL": "capture-test",
                    "UNITY_PASSWORD": "capture-test",
                },
            ),
            patch.object(validation, "invoke_unity", side_effect=editor),
        ):
            args = [
                "run",
                "--unity-version",
                "6000.5.2f1",
                "--unity-editor-path",
                "GraphicsFixture",
                "--package-root",
                str(REPO_ROOT),
                "--label",
                "graph-test",
                "--graph-canvas-capture",
            ]
            canvas = Path(directory) / "dxaudio-results-6000.5.2f1-graph-test/graph-canvas"
            tools = Path(directory) / "tooling"
            shutil.copytree(
                REPO_ROOT / "scripts",
                tools / "scripts",
                ignore=shutil.ignore_patterns(".venv", "__pycache__"),
            )
            renderer = tools / validation.CAPTURE_RENDERER
            renderer.parent.mkdir(parents=True)
            renderer.write_text("// The renderer of another revision.\n", encoding="utf-8")
            for checkout in (REPO_ROOT, tools):
                with (
                    self.subTest(checkout=checkout),
                    patch.object(validation, "TOOLING_ROOT", checkout),
                ):
                    assert validation.main(args) == 0
                    report = json.loads((canvas / "report.json").read_text(encoding="utf-8"))
                    assert report.get("monitor") == validation.monitor_capture_hashes(canvas)
                    assert (canvas / "manual/capture-manifest.json").is_file() == (
                        checkout == REPO_ROOT
                    )

    @staticmethod
    def write_capture(
        path: Path,
        revision: str,
        maximum: float,
        graphics: str = "Direct3D11",
        *,
        size: tuple[int, int] = (2, 2),
    ) -> None:
        path.mkdir(exist_ok=True)
        sample = {"frames": 300, "medianMs": 1.0, "p95Ms": 2.0, "maximumMs": maximum}
        report = {
            "revision": revision,
            "unity": "6000.5.2f1",
            "graphicsApi": graphics,
            "graphicsDevice": "Fixture GPU",
            "processor": "Fixture CPU",
            "skin": "dark",
            "width": size[0],
            "height": size[1],
            "nodes": 16,
            "edges": 32,
            "modules": 8,
            "moving": sample,
            "stationary": sample,
        }
        (path / "report.json").write_text(json.dumps(report), encoding="utf-8")

        for shade, name in enumerate(("overview.png", "module.png", "cue-authoring.png"), 1):
            pixels = (b"\0" + bytes([shade]) * (3 * size[0])) * size[1]
            GraphCanvasCaptureTests.write_png(path / name, *size, pixels)

    @staticmethod
    def png_chunk(name: bytes, payload: bytes) -> bytes:
        return (
            struct.pack(">I", len(payload))
            + name
            + payload
            + struct.pack(">I", zlib.crc32(name + payload))
        )

    @staticmethod
    def write_png(path: Path, width: int, height: int, pixels: bytes) -> None:
        chunk = GraphCanvasCaptureTests.png_chunk
        header = struct.pack(">IIBBBBB", width, height, 8, 2, 0, 0, 0)
        path.write_bytes(
            b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", header)
            + chunk(b"IDAT", zlib.compress(pixels))
            + chunk(b"IEND", b"")
        )


class PlayerBuildTests(unittest.TestCase):
    def run_allocation_lane(self, player_origin: str) -> tuple[int, list[float], str]:
        """Run the IL2CPP allocation lane with a fake editor and player, and return the limits each one got."""
        limits: list[float] = []

        def process(
            command: Sequence[str],
            environment: dict[str, str],
            log_path: Path,
            _observation_path: Path,
            timeout: float,
            _stall: int,
            _grace: int,
            _watch_tests: bool,
        ) -> validation.ProcessObservation:
            limits.append(timeout)
            if command[0].endswith(validation.ALLOCATION_PLAYER):
                log_path.write_text("player\n", encoding="utf-8")
                return validation.ProcessObservation(origin=player_origin, exit_code=124)
            assert command[command.index("-buildTarget") + 1] == "Win64"
            output = Path(environment["DXAUDIO_PLAYER_OUTPUT"])
            output.mkdir(parents=True)
            (output / "GameAssembly.dll").write_bytes(b"il2cpp")
            log_path.write_text("DxAudio IL2CPP build validation passed.\n", encoding="utf-8")
            return validation.ProcessObservation(
                origin="process-exit", raw_exit_code=0, exit_code=0
            )

        errors = io.StringIO()
        with (
            tempfile.TemporaryDirectory() as directory,
            patch.dict(
                os.environ,
                {
                    "RUNNER_TEMP": directory,
                    "UNITY_SERIAL": "dummy-serial",
                    "UNITY_EMAIL": "dummy-email",
                    "UNITY_PASSWORD": "dummy-password",
                },
            ),
            patch.object(validation, "invoke_unity", side_effect=process),
            contextlib.redirect_stdout(io.StringIO()),
            contextlib.redirect_stderr(errors),
        ):
            arguments = [
                "run",
                "--unity-version",
                "6000.5.2f1",
                "--unity-editor-path",
                "Fixture",
                "--package-root",
                str(REPO_ROOT),
                "--il2cpp-allocations",
            ]
            status = validation.main(arguments)
        return status, limits, errors.getvalue()

    def test_the_il2cpp_limits_cap_the_editor_and_the_player(self) -> None:
        status, limits, errors = self.run_allocation_lane("wall-timeout")
        assert status == 1
        # The default editor limit (2400 s) is longer than the workflow step, so the build's own limit must apply.
        assert len(limits) == 2, limits
        assert validation.IL2CPP_BUILD.seconds - 60 < limits[0] <= validation.IL2CPP_BUILD.seconds
        assert limits[1] == validation.ALLOCATION_RUN_SECONDS
        assert "The IL2CPP allocation player did not exit within 600 seconds." in errors, errors

    def test_the_rig_has_each_name_and_log_line_the_validator_reads(self) -> None:
        # Only a licensed run compiles the rig, so its names and log lines are checked here.
        folder = REPO_ROOT / ".net-tests/UnityValidation"
        smoke = (folder / "SmokePlayerBuild.cs").read_text(encoding="utf-8")
        errors = (folder / "PlayerBuildErrors.cs").read_text(encoding="utf-8")
        build = (folder / "AllocationPlayerBuild.cs").read_text(encoding="utf-8")
        results = (folder / "AllocationPlayerResults.cs").read_text(encoding="utf-8")
        for source, line in (
            (smoke, f"public static void {validation.WEBGL_BUILD.method}()"),
            (smoke, f'Build("{validation.WEBGL_BUILD.kind}", '),
            (smoke, f"public static void {validation.ANDROID_BUILD.method}()"),
            (
                smoke,
                f'Build("{validation.ANDROID_BUILD.kind}", BuildTarget.Android, "{validation.ANDROID_APK}")',
            ),
            (smoke, "AndroidArchitecture.ARMv7;"),
            (smoke, "ScriptingImplementation.IL2CPP);"),
            (smoke, '$"DxAudio {kind} build took {seconds} s."'),
            (smoke, '$"DxAudio {kind} build validation passed."'),
            (smoke, "new PlayerBuildErrors(kind)"),
            (errors, '$"DxAudio {_kind} build error: {error}"'),
            # An IL2CPP error names its cause after a long command line, so the end of the line must survive.
            (errors, "line.Substring(line.Length - MaximumEndLength)"),
            (build, f'Executable = "{validation.ALLOCATION_PLAYER}"'),
            (build, f'new PlayerBuildErrors("{validation.IL2CPP_BUILD.kind}")'),
            (build, '$"DxAudio IL2CPP build took {seconds} s."'),
            (build, f'Debug.Log("{validation.IL2CPP_BUILD.receipt}")'),
            (build, 'Environment.GetEnvironmentVariable("DXAUDIO_PLAYER_OUTPUT")'),
            (results, 'Environment.GetEnvironmentVariable("DXAUDIO_PLAYER_RESULTS")'),
            (results, "testResults.ToXml(true).OuterXml"),
        ):
            assert line in source, line
        assert (
            validation.IL2CPP_TIME_PATTERN.fullmatch("DxAudio IL2CPP build took 75.3 s.")
            is not None
        )
        assert validation.IL2CPP_BUILD.receipt == "DxAudio IL2CPP build validation passed."
        assert (
            validation.ANDROID_BUILD.time_pattern.fullmatch("DxAudio Android build took 212.4 s.")
            is not None
        )
        assert validation.ANDROID_IL2CPP_LIBRARY == "lib/armeabi-v7a/libil2cpp.so"
        # The marker must stay out of the smoke scene's reach, or it proves nothing about stripping.
        scene = (folder / "WebGlSmokePlayer.cs").read_text(encoding="utf-8")
        player = (REPO_ROOT / "Runtime/Players/SfxPlayer.cs").read_text(encoding="utf-8")
        for source in (smoke, scene, player):
            assert validation.ANDROID_RUNTIME_MARKER not in source
        assert (REPO_ROOT / f"Runtime/Core/{validation.ANDROID_RUNTIME_MARKER}.cs").is_file()
        assert "ManagedStrippingLevel.Minimal);" in smoke
        tier_tests = (REPO_ROOT / "Tests/Editor/Core/Dsp/CrossPlatformTierTests.cs").read_text(
            encoding="utf-8"
        )
        tier_catalog = (
            REPO_ROOT / "Tests/Editor/Core/Dsp/CrossPlatformFixtureCatalog.cs"
        ).read_text(encoding="utf-8")
        assert f"class {validation.TIER_TWO_REPORT_FIXTURE}" in tier_tests
        assert f"void {validation.TIER_TWO_REPORT_CASE}()" in tier_tests
        assert f'"{validation.TIER_TWO_REPORT_PREFIX}' in tier_catalog
        assert (
            "void TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound()"
            in tier_tests
        )

    @staticmethod
    def _il2cpp_result_xml(
        report_output: str,
        *,
        report_failed: bool = False,
        include_report_output: bool = True,
    ) -> str:
        output_node = (
            f"<output><![CDATA[{report_output}]]></output>" if include_report_output else ""
        )
        cases_by_fixture: dict[str, list[tuple[str, bool, str]]] = {
            "StructKeyAllocationTests": [
                ("The counter sees one allocation in a one-call window", False, ""),
                ("The counter sees allocations in a many-call window", False, ""),
            ],
            "MusicDuckStackTests": [("ReleasingAndClearingWarmedDucksDoesNotAllocate", False, "")],
            "DspWarmCacheTests": [("WarmCase", False, "")],
            "DspClockPatternLoopTests": [("ClockCase", False, "")],
            "DspLiveVoiceCoreTests": [("LiveCase", False, "")],
            "CrossPlatformTierTests": [
                (
                    "TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound",
                    False,
                    "",
                ),
                ("NonBitExactTierTwoFixturesAreReported", report_failed, output_node),
            ],
            "AllocationTests": [
                ("TheProfilerSeesASingleTransientAllocation", False, ""),
                (
                    "ReplacingAnOverrideAndItsBusReusesEveryMusicVoice",
                    False,
                    "<output>Music timing for Tick\nMusic timing for override and release</output>",
                ),
                (
                    "LiveControlWritesAndReadsReuseTheBoundSlot",
                    False,
                    "<output>Live control on test CPU</output>",
                ),
                (
                    "UpdatingALiveVoiceReusesTheHighRateRing",
                    False,
                    "<output>Live voice on test CPU</output>",
                ),
                (
                    "UpdatingAHeldLoopReusesTheVoiceWithoutAllocating",
                    False,
                    "<output>Held loop timing for updates on test CPU</output>",
                ),
            ],
        }
        suites: list[str] = []
        total_passed = 0
        total_failed = 0
        for fixture, cases in cases_by_fixture.items():
            parts: list[str] = []
            passed = 0
            failed = 0
            for name, is_failed, extra in cases:
                full_name = f"WallstopStudios.DxAudio.Tests.Editor.{fixture}.{name}"
                if is_failed:
                    failed += 1
                    parts.append(
                        f'<test-case name="{name}" fullname="{full_name}" result="Failed">'
                        f"{extra}<failure><message>Fixture exceeded Tier 2 bound.</message></failure></test-case>"
                    )
                else:
                    passed += 1
                    parts.append(
                        f'<test-case name="{name}" fullname="{full_name}" result="Passed">{extra}</test-case>'
                    )
            total_passed += passed
            total_failed += failed
            suite_result = "Failed" if failed else "Passed"
            suites.append(
                f'<test-suite type="TestFixture" name="{fixture}" result="{suite_result}" '
                f'total="{passed + failed}" passed="{passed}" failed="{failed}" inconclusive="0" skipped="0">'
                f"{''.join(parts)}</test-suite>"
            )
        root_result = "Failed" if total_failed else "Passed"
        return (
            f'<test-suite type="TestSuite" name="DxAudioAllocations" result="{root_result}" '
            f'total="{total_passed + total_failed}" passed="{total_passed}" failed="{total_failed}" '
            f'inconclusive="0" skipped="0">{"".join(suites)}</test-suite>'
        )

    def test_check_allocation_result_prints_and_requires_tier_two_report(self) -> None:
        all_exact = (
            "CrossPlatformTier2: 39/39 bit-exact, 0 non-bit-exact. Non-bit-exact fixtures: none.\n"
        )
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            passed = validation.check_allocation_result(
                validation.parse_nunit_result_from_text(self._il2cpp_result_xml(all_exact))
            )
        assert passed == 13
        assert all_exact.strip() in output.getvalue()
        assert "IL2CPP Music timings" in output.getvalue()
        assert "Music timing for Tick" in output.getvalue()
        assert "Music timing for override and release" in output.getvalue()
        assert "IL2CPP Live control timings" in output.getvalue()
        assert "Live control on test CPU" in output.getvalue()
        assert "IL2CPP Live voice timings" in output.getvalue()
        assert "Live voice on test CPU" in output.getvalue()
        assert "IL2CPP Held loop timings" in output.getvalue()
        assert "Held loop timing for updates on test CPU" in output.getvalue()

        with_noise = (
            "unrelated prefix\n"
            "CrossPlatformTier2: 38/39 bit-exact, 1 non-bit-exact. Non-bit-exact fixtures:\n"
            "  - effect.phaser: hash=1111111111111111 (ref=2222222222222222) diff=12/960 maxDiff=2.235e-007 bound=9.537e-007\n"
            "unrelated suffix\n"
        )
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            validation.check_allocation_result(
                validation.parse_nunit_result_from_text(self._il2cpp_result_xml(with_noise))
            )
        printed = output.getvalue()
        assert "CrossPlatformTier2: 38/39 bit-exact, 1 non-bit-exact." in printed
        assert "  - effect.phaser:" in printed
        assert "unrelated prefix" not in printed
        assert "unrelated suffix" not in printed

        failed_output = io.StringIO()
        with contextlib.redirect_stdout(failed_output):
            _expect_validation_failure(
                lambda: validation.check_allocation_result(
                    validation.parse_nunit_result_from_text(
                        self._il2cpp_result_xml(with_noise, report_failed=True)
                    )
                )
            )
        assert "CrossPlatformTier2: 38/39 bit-exact, 1 non-bit-exact." in failed_output.getvalue()
        assert "  - effect.phaser:" in failed_output.getvalue()

        _expect_validation_failure(
            lambda: validation.check_allocation_result(
                validation.parse_nunit_result_from_text(
                    self._il2cpp_result_xml("", include_report_output=False)
                )
            )
        )
        _expect_validation_failure(
            lambda: validation.check_allocation_result(
                validation.parse_nunit_result_from_text(
                    self._il2cpp_result_xml("unrelated noise only\n")
                )
            )
        )


@unittest.skipIf(sys.platform == "win32", "taskkill /T stops the whole tree on Windows.")
class StopTests(unittest.TestCase):
    def test_a_run_that_ignores_sigint_still_loses_its_editor(self) -> None:
        # The editor has a session of its own, so killing only the run's group would leave it with a seat.
        with tempfile.TemporaryDirectory() as folder:
            noted = Path(folder) / "editor.pid"
            editor = (
                "import signal, time; signal.signal(signal.SIGINT, signal.SIG_IGN); time.sleep(60)"
            )
            run = (
                "import pathlib, signal, subprocess, sys, time\n"
                "signal.signal(signal.SIGINT, signal.SIG_IGN)\n"
                f"child = subprocess.Popen([sys.executable, '-c', {editor!r}], start_new_session=True)\n"
                f"pathlib.Path({str(noted)!r}).write_text(str(child.pid))\n"
                "time.sleep(60)\n"
            )
            process = subprocess.Popen([sys.executable, "-c", run], start_new_session=True)
            editor_pid = 0
            try:
                for _ in range(200):
                    if noted.is_file() and noted.read_text(encoding="utf-8"):
                        break
                    time.sleep(0.05)
                editor_pid = int(noted.read_text(encoding="utf-8"))
                worker = validation.Worker("hung", [], Path(folder) / "hung.log", process=process)
                with (
                    patch.object(validation, "STOP_SECONDS", 1.0),
                    contextlib.redirect_stdout(io.StringIO()),
                ):
                    # The cleanup path under test has no public entry but the whole command.
                    stopped = validation._stop(worker)  # pyright: ignore[reportPrivateUsage]
                # Escalation fails the run even when both kills work. Keep proving that
                # it actually stops the worker and the editor in its separate session.
                assert not stopped
                assert process.poll() is not None
                for _ in range(100):
                    if not running(editor_pid):
                        break
                    time.sleep(0.05)
                assert not running(editor_pid)
            finally:
                process.kill()
                process.wait()
                if sys.platform != "win32" and editor_pid and running(editor_pid):
                    os.kill(editor_pid, signal.SIGKILL)


def running(pid: int) -> bool:
    """True while the process exists and is not a zombie that waits for its parent."""
    shown = subprocess.run(
        ["ps", "-o", "stat=", "-p", str(pid)],  # noqa: S607 - POSIX utility.
        capture_output=True,
        text=True,
        check=False,
    )
    state = shown.stdout.strip()
    return bool(state) and not state.startswith("Z")


class NUnitValidationTests(unittest.TestCase):
    def test_accepts_a_complete_passing_run(self) -> None:
        root = validation.parse_nunit_result_from_text(_nunit())
        assert validation.assert_passing_nunit_result(root) == 2

    def test_optional_suite_must_match_the_dependency_state(self) -> None:
        root = validation.parse_nunit_result_from_text(_nunit())
        validation.check_integration_results(root, "UnityHelpers", False)
        _expect_validation_failure(
            lambda: validation.check_integration_results(root, "UnityHelpers", True)
        )

        suite = '<test-suite type="Assembly" name="WallstopStudios.DxAudio.Tests.Integration.UnityHelpers.dll" passed="1">{}</test-suite>'
        empty = validation.parse_nunit_result_from_text(_nunit(suites=suite.format("")))
        _expect_validation_failure(
            lambda: validation.check_integration_results(empty, "UnityHelpers", True)
        )

        case = '<test-case fullname="Adapter.ReplaysDraws" result="Passed" duration="1.000"/>'
        present = validation.parse_nunit_result_from_text(_nunit(suites=suite.format(case)))
        validation.check_integration_results(present, "UnityHelpers", True)
        _expect_validation_failure(
            lambda: validation.check_integration_results(present, "UnityHelpers", False)
        )

    def test_rejects_an_unaccounted_case(self) -> None:
        root = validation.parse_nunit_result_from_text(_nunit(passed=1, total=2))
        _expect_validation_failure(lambda: validation.assert_passing_nunit_result(root))

    def test_rejects_a_dtd(self) -> None:
        _expect_validation_failure(
            lambda: validation.parse_nunit_result_from_text(
                '<!DOCTYPE test-run [<!ENTITY x SYSTEM "file:///x">]>' + _nunit()
            )
        )

    def test_rejects_a_doctype_after_a_comment(self) -> None:
        _expect_validation_failure(
            lambda: validation.parse_nunit_result_from_text(
                '<!--comment--><!DOCTYPE test-run [<!ENTITY x "expanded">]><test-run>&x;</test-run>'
            )
        )
        _expect_validation_failure(
            lambda: validation.parse_nunit_result_from_text(
                '<?xml version="1.0"?><!DOCTYPE test-run><test-run/>'
            )
        )
        _expect_validation_failure(
            lambda: validation.parse_nunit_result_from_text(
                '<?xml version="1.0"?><!--comment--><!DOCTYPE test-run '
                '[<!ENTITY x "expanded">]><test-run>&x;</test-run>'
            )
        )

    def test_accepts_doctype_text_inside_test_output(self) -> None:
        document = _nunit(
            passed=1,
            total=1,
            cases='<test-case fullname="Case.Text" result="Passed" duration="0.100">'
            "<output><![CDATA[<!DOCTYPE harmless>]]></output></test-case>",
        )
        root = validation.parse_nunit_result_from_text(document)
        assert validation.assert_passing_nunit_result(root) == 1

    def test_rejects_an_invalid_duration(self) -> None:
        root = validation.parse_nunit_result_from_text(
            _nunit(cases='<test-case fullname="Case.One" result="Passed" duration="NaN"/>')
        )
        _expect_validation_failure(lambda: validation.write_nunit_timings(root))


class TimingTests(unittest.TestCase):
    def test_orders_slowest_first_and_warns_past_the_fixture_budget(self) -> None:
        document = (
            '<test-run result="Passed" passed="2" total="2" failed="0" skipped="0" '
            'inconclusive="0"><test-suite type="TestFixture" fullname="SlowFixture" '
            'duration="120.100">'
            '<test-case fullname="Case.Slow" result="Passed" duration="2.850"/>'
            '<test-case fullname="Case.Fast" result="Passed" duration="0.100"/>'
            "</test-suite></test-run>"
        )
        output = io.StringIO()
        with (
            patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": ""}),
            contextlib.redirect_stdout(output),
        ):
            validation.write_nunit_timings(validation.parse_nunit_result_from_text(document))
        text = output.getvalue()
        assert text.index("2.850s  Case.Slow") < text.index("0.100s  Case.Fast")
        assert "::warning::Fixture SlowFixture took 120.100s" in text

    def test_keeps_callback_and_loudness_timings_together_for_each_listener(
        self,
    ) -> None:
        cases = ""
        for channels in (2, 8):
            cases += (
                '<test-case fullname="WallstopStudios.DxAudio.Tests.Editor.AudioMixBusTests.'
                f'AListenerPeakTapUsesLessThanOnePercentOfABlockDeadline({channels},False)" '
                'result="Passed" duration="0.1">'
                f"<output>Listener meter tap, {channels} channels\n"
                f"Added loudness drain per 16 blocks at {channels} channels</output></test-case>"
            )
        cases += (
            '<test-case fullname="Other" result="Passed" duration="0.1">'
            "<output>Listener meter tap, unrelated</output></test-case>"
        )
        with (
            patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": ""}),
            contextlib.redirect_stdout(io.StringIO()) as output,
        ):
            validation.write_nunit_timings(
                validation.parse_nunit_result_from_text(_nunit(cases=cases))
            )
        lines = output.getvalue()
        assert lines.index("Listener meter tap, 2") < lines.index("16 blocks at 2")
        assert lines.index("16 blocks at 2") < lines.index("Listener meter tap, 8")
        assert lines.index("Listener meter tap, 8") < lines.index("16 blocks at 8")
        assert "unrelated" not in lines

    def test_reports_scoped_measurements_but_keeps_samples_out_of_the_summary(
        self,
    ) -> None:
        document = (
            '<test-run result="Passed" passed="3" total="3" failed="0" skipped="0" '
            'inconclusive="0">'
            '<test-case fullname="WallstopStudios.DxAudio.Tests.Editor.DspHostTests.RecordDspRenderWallTime(8)" '
            'result="Passed" duration="0.200"><output>DxAudio DSP render: Noise Gate, '
            "added p95 534.00 us</output></test-case>"
            '<test-case fullname="WallstopStudios.DxAudio.Tests.Editor.DspDistortionTimingTests.RecordDistortionStageCosts" '
            'result="Passed" duration="0.400"><output>DxAudio Distortion samples: 0,1/2/3</output></test-case>'
            '<test-case fullname="WallstopStudios.DxAudio.Tests.Editor.MixMonitorNativeAudioTests.'
            'MusicSpectrumRespondsToDucksAndSfxMeterFollowsPan" result="Passed" duration="0.330">'
            "<output>Held loop output peak ratio 0.500000 at half gain.\n"
            "Timed start gaps at 48000 Hz: 24000 samples for a 0.5 s delay.\n"
            "Unrelated line.</output></test-case>"
            "</test-run>"
        )
        output = io.StringIO()
        with (
            patch.dict(os.environ, {"GITHUB_STEP_SUMMARY": ""}),
            contextlib.redirect_stdout(output),
        ):
            validation.write_nunit_timings(validation.parse_nunit_result_from_text(document))
        text = output.getvalue()
        assert "DxAudio DSP render: Noise Gate, added p95 534.00 us" in text
        assert "DxAudio Distortion samples: 0,1/2/3" in text
        assert "Unity EditMode Rendered loop output" in text
        assert "Held loop output peak ratio 0.500000 at half gain." in text
        assert "Timed start gaps at 48000 Hz: 24000 samples for a 0.5 s delay." in text
        assert "Unrelated line." not in text


class ActivationTests(unittest.TestCase):
    def test_only_a_pre_startup_seat_error_is_transient(self) -> None:
        with tempfile.TemporaryDirectory(prefix="dxaudio-activation-") as directory:
            root = Path(directory)
            log = root / "editmode.log"
            results = root / "results.xml"
            log.write_text("[Licensing::Client] Error: Code 20111\n", encoding="utf-8")
            assert validation.is_transient_activation(log, results)
            log.write_text(
                "Application.AssetDatabase Initial Refresh Start\n"
                "[Licensing::Client] Error: Code 20111\n",
                encoding="utf-8",
            )
            assert not validation.is_transient_activation(log, results)
            log.write_text(
                "[Licensing::Client] Error: Code 20113 serial expired\n",
                encoding="utf-8",
            )
            assert not validation.is_transient_activation(log, results)
            results.write_text("<test-run/>", encoding="utf-8")
            log.write_text("[Licensing::Client] Error: Code 20111\n", encoding="utf-8")
            assert not validation.is_transient_activation(log, results)


class WatchdogTests(unittest.TestCase):
    def _invoke(
        self, script: str, *, timeout: float, stall: int, grace: int
    ) -> tuple[validation.ProcessObservation, Path]:
        directory = Path(tempfile.mkdtemp(prefix="dxaudio-watchdog-"))
        self.addCleanup(shutil.rmtree, directory, True)
        editor = directory / "editor.py"
        editor.write_text(script, encoding="utf-8")
        log = directory / "editmode.log"
        observation = directory / "observation.json"
        result = validation.invoke_unity(
            [sys.executable, str(editor), str(log)],
            dict(os.environ),
            log,
            observation,
            timeout,
            stall,
            grace,
            True,
        )
        return result, log

    def test_wall_timeout_returns_124_and_kills_the_child(self) -> None:
        observation, _ = self._invoke("import time\ntime.sleep(20)\n", timeout=1, stall=0, grace=0)
        assert observation.origin == "wall-timeout"
        assert observation.exit_code == 124

    def test_completion_grace_preserves_the_reported_code(self) -> None:
        observation, _ = self._invoke(
            "import sys,time\n"
            "from pathlib import Path\n"
            "Path(sys.argv[1]).write_text("
            "'Test run completed. Exiting with code 0 (Ok). Run completed.\\n')\n"
            "time.sleep(20)\n",
            timeout=5,
            stall=0,
            grace=1,
        )
        assert observation.origin == "completion-grace"
        assert observation.exit_code == 0
        assert observation.completion_exit_code == 0

    def test_stall_timeout_returns_125(self) -> None:
        observation, _ = self._invoke("import time\ntime.sleep(20)\n", timeout=20, stall=1, grace=0)
        assert observation.origin == "stall-timeout"
        assert observation.exit_code == 125


class MainTests(unittest.TestCase):
    def test_worker_born_during_snapshot_needs_immediate_access_and_confirmation(
        self,
    ) -> None:
        row = editor_workers.ProcessEntry(parent=1, pid=2, image="Unity.exe")
        other = editor_workers.ProcessEntry(parent=3, pid=4, image="Unity.exe")
        for access, again, born, accepted in (
            (True, True, 101, True),
            (True, True, 102, True),
            (True, False, 101, False),
            (True, True, 103, False),
            (False, True, 101, False),
            (False, True, 99, True),
        ):
            kernel = Mock()
            kernel.OpenProcess.side_effect = [1, 2] if access else [1, None, 2]
            kernel.CreateToolhelp32Snapshot.return_value = 3
            kernel.Process32NextW.return_value = False
            workers = editor_workers.EditorWorkers(kernel, 1)
            with (
                patch.object(
                    editor_workers,
                    "ProcessEntry",
                    side_effect=[row, row if again else other, row],
                ),
                patch.object(workers, "_clock", side_effect=[100, 102, 200, 202, 210, 212]),
                patch.object(workers, "_lifetime", side_effect=[(1, 300), (born, 250)]),
            ):
                for _ in range(3):
                    workers.sample()
                try:
                    codes = workers.results()
                except OSError as error:
                    if "PID 2" not in str(error):
                        raise
                    codes = None
                finally:
                    workers.close()
                assert codes == ([0] if accepted else None)

    def test_import_workers_must_exit_cleanly_before_the_editor(self) -> None:
        ready = "EditMode ready after 2,700 seconds. Standby: 0.\n"
        done = "Test run completed. Exiting with code 0. Import workers idle. Standby: 1."
        message = ready + done
        with (
            tempfile.TemporaryDirectory() as directory,
            contextlib.redirect_stdout(io.StringIO()),
        ):
            project = Path(directory)
            logs = project / "Logs"
            logs.mkdir()
            observed = validation.ProcessObservation(origin="process-exit", worker_exit_codes=[])

            def check() -> None:
                validation.check_worker_exits(message, project, observed, "fixture")

            _expect_validation_failure(check)
            observed.worker_exit_codes = [0]
            check()
            for invalid in (
                done,
                ready + ready + done,
                done + "\n" + ready,
                ready.replace("Standby: 0", "Standby: 2") + done,
                "EditMode ready after ?\n" + message,
                "EditMode startup failed: error\n" + message,
                message + "\nEditMode cleanup failed: error",
                ready + done.replace("code 0", "code 2") + "\n" + done,
            ):
                message = invalid
                _expect_validation_failure(check)
            message = ready + done
            observed.completion_exit_code = 2
            _expect_validation_failure(check)
            observed.completion_exit_code = 0
            for index in range(2):
                (logs / f"AssetImportWorker{index}.log").touch()
            _expect_validation_failure(check)
            for status in (1, 259, 3221225477):
                observed.worker_exit_codes = [0, status]
                _expect_validation_failure(check)
            observed.worker_exit_codes = [0, 0]
            check()
            with patch.object(sys, "platform", "win32"):
                observed.worker_exit_codes = None
                _expect_validation_failure(check)
            observed.worker_exit_codes = [0, 0]
            message = message.replace("Standby: 1.", "Standby: 2.")
            check()
            message = message.replace("Standby: 2.", "Standby: 3.")
            _expect_validation_failure(check)

    def test_import_workers_on_the_affected_editor_and_crash_after_passing_tests(
        self,
    ) -> None:
        def stage(command: Sequence[str], **_options: object) -> subprocess.CompletedProcess[str]:
            docs = Path(command[command.index("--docs-destination") + 1])
            for relative, definition in doc_examples.definitions(with_integration=False).items():
                path = docs / relative
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_text(json.dumps(definition), encoding="utf-8")
                (path.parent / "DocSnippet1.cs").write_text("class Example {}", encoding="utf-8")
            return subprocess.CompletedProcess(command, 0)

        def crash(
            command: Sequence[str], _env: dict[str, str], log: Path, *_args: object
        ) -> validation.ProcessObservation:
            results = Path(command[command.index("-testResults") + 1])
            results.write_text(_nunit(), encoding="utf-8")
            log.write_text("Test run completed. Exiting with code 0.\n", encoding="utf-8")
            return validation.ProcessObservation(
                origin="process-exit", raw_exit_code=3221225477, exit_code=3221225477
            )

        for version in ("2021.3.45f1", "6000.5.2f1", "6000.5.8f1"):
            with (
                self.subTest(version=version),
                tempfile.TemporaryDirectory() as directory,
                patch.dict(os.environ, {"RUNNER_TEMP": directory}, clear=True),
                patch.object(subprocess, "run", side_effect=stage),
                patch.object(validation, "invoke_unity", side_effect=crash) as editor,
                contextlib.redirect_stdout(io.StringIO()),
                contextlib.redirect_stderr(io.StringIO()) as errors,
            ):
                status = validation.main(
                    [
                        "run",
                        "--activated",
                        "--unity-version",
                        version,
                        "--unity-editor-path",
                        "ShutdownFixture",
                        "--package-root",
                        str(REPO_ROOT),
                    ]
                )
                editor.assert_called_once()
                assert status == 1
                assert "Unity failed with exit code 3221225477" in errors.getvalue()
                assert editor.call_args.args[1].get("UNITY_VERSION") == version
                args = editor.call_args.args[0]
                assert args[args.index("-testPlatform") + 1] == "EditMode"
                assert "-quit" not in args
                if version == "6000.5.2f1":
                    assert "-runTests" not in args
                    assert args.count("-desiredWorkerCount") == 1
                    assert args[args.index("-desiredWorkerCount") + 1] == "1"
                    assert args[args.index("-executeMethod") + 1] == (
                        "WallstopStudios.DxAudio.Validation.EditModeRun.Run"
                    )
                else:
                    assert "-runTests" in args
                    assert "-executeMethod" not in args
                    assert "-desiredWorkerCount" not in args
                for flag, value in (
                    ("-refreshImportMode", "InProcess"),
                    ("-standbyWorkerCount", "1"),
                    ("-idleWorkerShutdownDelay", "100"),
                ):
                    if version == "6000.5.2f1":
                        assert args.count(flag) == 1, flag
                        assert args[args.index(flag) + 1] == value
                    else:
                        assert flag not in args

    def test_tail_prints_a_redacted_result_and_failure(self) -> None:
        with tempfile.TemporaryDirectory(prefix="dxaudio-tail-") as directory:
            root = Path(directory)
            log = root / "unity.log"
            results = root / "results.xml"
            log.write_text("synthetic-redaction-value\n", encoding="utf-8")
            results.write_text(
                '<test-run><test-case fullname="Case.Failed" result="Failed" duration="2.325">'
                "<failure><message>bad synthetic-redaction-value value</message></failure>"
                "</test-case></test-run>",
                encoding="utf-8",
            )
            output = io.StringIO()
            with (
                patch.dict(
                    os.environ,
                    {
                        "UNITY_PASSWORD": "synthetic-redaction-value",
                        "RUNNER_TEMP": "",
                        "GITHUB_STEP_SUMMARY": "",
                    },
                    clear=False,
                ),
                contextlib.redirect_stdout(output),
            ):
                status = validation.main(
                    ["tail", "--log-path", str(log), "--results-path", str(results)]
                )
            assert status == 0
            text = output.getvalue()
            assert "synthetic-redaction-value" not in text
            assert "1 failed case(s)" in text
            assert "2.325s  Case.Failed" in text


if __name__ == "__main__":
    unittest.main()
