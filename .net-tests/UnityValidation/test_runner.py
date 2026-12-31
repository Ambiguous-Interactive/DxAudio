"""Negative controls for the disposable Unity CI runner."""

from concurrent.futures import ThreadPoolExecutor
import contextlib
import http.client
import io
import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import sys
import tempfile
import time
import unittest
from unittest import mock
import urllib.error

import _fake_lifetime


ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / "scripts"))
sys.path.insert(0, str(ROOT / "scripts" / "unity"))
sys.path.insert(0, str(ROOT / ".net-tests"))
import lint_atomic_state  # noqa: E402 - scripts/ is on the path only from here.
import prepare_analyzers  # noqa: E402 - .net-tests/ is on the path only from here.
import unity_validation  # noqa: E402 - the validator's folder is on the path only from here.
VERSION = "2021.3.45f1"
FAKE_EDITOR = r"""import json
import os
import subprocess
import sys
import time
import zipfile
from pathlib import Path

args = sys.argv[1:]
def value(flag):
    return args[args.index(flag) + 1]

control = os.environ.get("CONTROL", "")
license = Path(__file__).with_name("license")
log = Path(value("-logFile"))
if os.environ.get("FAKE_CALLS"):
    import _fake_lifetime
    # One file per editor, renamed into place: on Windows, appends from editors that start together are not atomic.
    calls = Path(os.environ["FAKE_CALLS"])
    calls.mkdir(exist_ok=True)
    name = Path(value("-projectPath")).name if "-projectPath" in args else ""
    credentials = any(os.environ.get(key) for key in ("UNITY_SERIAL", "UNITY_EMAIL", "UNITY_PASSWORD"))
    record = {"project": name, "serial": "-serial" in args, "credentials": credentials, "pid": os.getpid()}
    record["category"] = value("-testCategory") if "-testCategory" in args else ""
    stem = f"{time.time_ns():020d}-{os.getpid()}"
    record["marker"] = str(calls / f"{stem}.lock")
    lifetime = _fake_lifetime.hold(Path(record["marker"]))
    (calls / f"{stem}.tmp").write_text(json.dumps(record), encoding="utf-8")
    os.replace(calls / f"{stem}.tmp", calls / f"{stem}.json")
if "-projectPath" not in args:
    # A license activation: it opens no project and quits.
    log.write_text("Unity fake activation\n", encoding="utf-8")
    if control == "wait-for-eof":
        sys.stdin.buffer.read(1)
        raise SystemExit(0)
    if os.environ.get("FAKE_ACTIVATION_STALL"):
        time.sleep(30)
    if "-quit" not in args or value("-password") != os.environ.get("UNITY_PASSWORD"):
        raise SystemExit(2)
    if control == "activation-refused":
        with log.open("a", encoding="utf-8") as stream:
            stream.write("[Licensing::Client] Error: Code 20111\n")
        raise SystemExit(1)
    license.write_text("active", encoding="utf-8")
    raise SystemExit(0)
project = Path(value("-projectPath"))
log.write_text("Unity fake compiler\n" + os.environ.get("FAKE_LOG_TEXT", ""), encoding="utf-8")
if not project.is_dir():
    raise SystemExit(2)
if "-serial" in args:
    if value("-password") != os.environ.get("UNITY_PASSWORD"):
        raise SystemExit(2)
elif not license.is_file():
    with log.open("a", encoding="utf-8") as stream:
        stream.write("No valid Unity Editor license found.\n")
    raise SystemExit(3)
if control == "rendezvous":
    # Each run waits for the other one, so runs that do not overlap fail.
    meeting = project.parent / "rendezvous"
    meeting.mkdir(exist_ok=True)
    (meeting / project.name).touch()
    give_up = time.monotonic() + 15
    while len(list(meeting.iterdir())) < int(os.environ.get("FAKE_MEETING", "2")):
        if time.monotonic() > give_up:
            raise SystemExit(7)
        time.sleep(0.05)
if control == "activation-once":
    first = project / "first-attempt"
    if not first.exists():
        first.write_text("20111", encoding="utf-8")
        with log.open("a", encoding="utf-8") as stream:
            stream.write("[Licensing::Client] Error: Code 20111\n")
        raise SystemExit(1)
if control in (
    "activation-expired",
    "activation-after-startup",
    "activation-persistent",
    "activation-other-code",
):
    with log.open("a", encoding="utf-8") as stream:
        if control == "activation-expired":
            stream.write("[Licensing::Client] Error: Code 20113 serial expired\n")
        elif control == "activation-after-startup":
            stream.write("Application.AssetDatabase Initial Refresh Start\n")
            stream.write("[Licensing::Client] Error: Code 20111\n")
        elif control == "activation-persistent":
            stream.write("[Licensing::Client] Error: Code 20111\n")
        else:
            stream.write("[Licensing::Client] Error: Code 201110\n")
    raise SystemExit(1)
if control == "licensing-observations":
    with log.open("a", encoding="utf-8") as stream:
        stream.write("while verifying Licensing Client signature synthetic-private-value\n")
        stream.write("LicensingClient has failed validation synthetic-private-value\n")
        stream.write("failed because channel doesn't exist synthetic-private-value\n")
if control == "stall" or (control == "webgl-stall" and "-buildTarget" in args):
    time.sleep(20)
    raise SystemExit(0)
if control == "completion-no-xml":
    with log.open("a", encoding="utf-8") as stream:
        stream.write("Test run completed. Exiting with code 0 (Ok). Run completed.\n")
    time.sleep(20)
    raise SystemExit(0)
if control == "chatty":
    for tick in range(1, 8):
        with log.open("a", encoding="utf-8") as stream:
            stream.write(f"tick {tick}\n")
        time.sleep(1)
if control == "timeout":
    child = Path(__file__).with_name("late-child.py")
    process = subprocess.Popen([sys.executable, str(child)])
    with log.open("a", encoding="utf-8") as stream:
        stream.write("Started descendant\n")
    time.sleep(20)
    raise SystemExit(0)
if "-testCategory" in args and (
    os.environ.get("DXAUDIO_CONCURRENT_WORKER") != "1" or "-testPlatform" not in args or value("-testPlatform") != "EditMode"
):
    raise SystemExit("Only paired EditMode projects can share cases.")
if "-runTests" in args and "-testPlatform" in args and value("-testPlatform") == "StandaloneWindows64":
    # The IL2CPP allocation lane: the test framework builds the player, and the build modifier's cleanup exits.
    settings = json.loads(Path(value("-testSettingsFile")).read_text(encoding="utf-8"))
    if "-quit" in args or "-executeMethod" in args or value("-buildTarget") != "Win64" or settings != {"scriptingBackend": "IL2CPP"}:
        raise SystemExit(2)
    if control == "il2cpp-build-error":
        # The error comes long before the end of the log, as it does after Unity's shutdown output.
        with log.open("a", encoding="utf-8") as stream:
            stream.write("DxAudio IL2CPP build error: Currently selected scripting backend (IL2CPP) is not installed.\n")
            stream.write("shutdown noise\n" * 50)
        raise SystemExit(1)
    if control != "il2cpp-missing-receipt":
        build = Path(os.environ["DXAUDIO_PLAYER_OUTPUT"])
        (build / "DxAudioAllocations_Data").mkdir(parents=True, exist_ok=True)
        player = build / "DxAudioAllocations.exe"
        player.write_text(f"#!{sys.executable}\n" + Path(__file__).with_name("fake-player.py").read_text(encoding="utf-8"), encoding="utf-8")
        player.chmod(0o755)
        if control == "il2cpp-mono-output":
            (build / "MonoBleedingEdge").mkdir()
        else:
            (build / "GameAssembly.dll").write_bytes(b"il2cpp")
        with log.open("a", encoding="utf-8") as stream:
            stream.write("DxAudio IL2CPP build took 12.5 s.\n")
            stream.write("DxAudio IL2CPP build validation passed.\n")
    raise SystemExit(0)
docs = project / "Assets/DocSnippets"
if docs.is_dir():
    assemblies = project / "Library/ScriptAssemblies"
    assemblies.mkdir(parents=True, exist_ok=True)
    if control != "missing-docs-assembly":
        (assemblies / "WallstopStudios.DxAudio.Documentation.Validation.dll").write_bytes(b"runtime")
    if control != "missing-editor-docs":
        editor_docs = assemblies / "WallstopStudios.DxAudio.Documentation.Editor.Validation.dll"
        editor_docs.write_bytes(b"" if control == "empty-editor-docs" else b"editor")
    if control == "missing-example":
        next(docs.glob("DocSnippet[0-9]*.cs")).unlink()
    if control == "wrong-docs-platform":
        path = docs / "Editor/DocSnippets.Editor.asmdef"
        data = json.loads(path.read_text(encoding="utf-8"))
        data["includePlatforms"] = []
        path.write_text(json.dumps(data), encoding="utf-8")
drain = "-executeMethod" in args and value("-executeMethod") == "WallstopStudios.DxAudio.Validation.EditModeRun.Run"
if "-runTests" in args or drain:
    if "-quit" in args or ("-runTests" in args and "-executeMethod" in args):
        raise SystemExit(2)
    if drain:
        run = project / "DxAudio/Tests/Editor/EditModeRun.cs"
        if not run.is_file() or not run.with_suffix(".cs.meta").is_file() or value("-testPlatform") != "EditMode":
            raise SystemExit("Missing EditMode drain fixture or wrong platform.")
    failed = 1 if control == "contradictory-result" else 0
    passed = 4 if os.environ.get("DXMESSAGING_VERSION") else 3
    probes = []
    if "-testCategory" in args:
        methods = {
            "!DxAudioAllocationIntegration": [
                ("PlayingACueWithAChainDoesNotAllocate", 9),
                ("RenderingANoiseGateThroughOpenAndCloseDoesNotAllocate", 1),
            ],
            "!DxAudioAllocationBase": [
                ("PlayingACueWithAGraphDoesNotAllocate", 7),
                ("PlayingACueOnAFullPoolDoesNotAllocate", 2),
                ("RenderingAMixBusBlockDoesNotAllocate", 1),
                ("AListenerPeakTapDoesNotAllocate", 4),
                ("AListenerPeakTapUsesLessThanOnePercentOfABlockDeadline", 4),
                ("ImpactSourcesAndSourceGraphDoNotAllocatePerBlock", 1),
                ("PlayingWithTheMixMonitorEnabledDoesNotAllocate", 1),
                ("GraphAuditionMetersAndSpectrumDoNotAllocateAtFullCapacity", 1),
            ],
        }
        for method, count in methods[value("-testCategory")]:
            for index in range(count):
                probes.append(f'<test-case fullname="Tests.{method}({index})" methodname="{method}" result="Passed" duration="0.500"/>')
        if control == "lost-probe" and os.environ.get("DXMESSAGING_VERSION"):
            probes.pop()
        passed += len(probes)
    if control == "render-timing":
        passed += 3
    fixture_time = "120.100" if control == "slow-fixture" else "4.100"
    scope = "WallstopStudios.DxAudio.Tests.Editor.AnalyzerActivation."
    skipped = int(control == "skipped-refresh")
    if "-refreshImportMode" in args and control != "missing-refresh":
        copies = 2 if control == "duplicate-refresh" else 1
        result = "Skipped" if skipped else "Passed"
        probes.extend([f'<test-case fullname="{scope}AssetRefreshStaysInProcessOnTheEditorAffectedByTheShutdownCrash" result="{result}" duration="0.010"/>'] * copies)
        passed += copies - skipped
    if drain:
        playback = "WallstopStudios.DxAudio.Tests.Editor.MixMonitorNativeAudioTests."
        for name, method in (
            ("transport", "TransportLoopsCapturedFramesAndCopiesTheirDataInPlayMode"),
            ("meter", "MusicSpectrumRespondsToDucksAndSfxMeterFollowsPan"),
        ):
            if control == "missing-" + name:
                continue
            copies = 2 if control == "duplicate-" + name else 1
            ignored = control == "skipped-" + name
            result = "Skipped" if ignored else "Passed"
            probes.extend([f'<test-case fullname="{playback}{method}" result="{result}" duration="0.500"/>'] * copies)
            skipped += int(ignored)
            passed += copies - int(ignored)
    parts = [
        f'<test-run result="Passed" passed="{passed}" total="{passed + skipped}" failed="{failed}" skipped="{skipped}" inconclusive="0">',
        f'<test-suite type="TestFixture" fullname="{os.environ.get("FAKE_FIXTURE", "AnalyzerFixtures")}" duration="{fixture_time}">',
    ]
    if control != "missing-activation":
        name = "OtherSuite." if control == "wrong-scope" else scope
        duration = "NaN" if control == "invalid-duration" else "2.850"
        parts.append(
            f'<test-case fullname="{name}AllExpectedAssembliesUseThePinnedAnalyzers" result="Passed" duration="{duration}"/>'
        )
    else:
        parts.append('<test-case fullname="OtherPassedCase" result="Passed" duration="0.400"/>')
    if control != "missing-reference-graph":
        parts.append(
            f'<test-case fullname="{scope}AssemblyDefinitionsMatchTheCompilerReferenceGraph" result="Passed" duration="0.100"/>'
        )
    else:
        parts.append(
            '<test-case fullname="OtherPassingReferenceCase" result="Passed" duration="0.100"/>'
        )
    parts.append(
        f'<test-case fullname="{scope}EditorOnlyAssembliesContainNoConcreteMonoBehaviours" result="Passed" duration="1.150"/>'
    )
    parts.append("</test-suite>")
    parts.extend(probes)
    if os.environ.get("DXMESSAGING_VERSION") and control != "missing-integration":
        suite_count = 2 if control == "mismatched-integration-count" else 1
        case = '<test-case fullname="IntegrationCase" result="Passed" duration="0.200"/>'
        if control == "empty-integration":
            parts.append(
                f'<test-suite type="Assembly" name="WallstopStudios.DxAudio.Tests.Integration.DxMessaging.dll" passed="{suite_count}"></test-suite>'
            )
            parts.append(case)
        else:
            parts.append(
                f'<test-suite type="Assembly" name="WallstopStudios.DxAudio.Tests.Integration.DxMessaging.dll" passed="{suite_count}">{case}</test-suite>'
            )
    elif os.environ.get("DXMESSAGING_VERSION"):
        parts.append('<test-case fullname="OtherTestOutsideIntegration" result="Passed" duration="0.200"/>')
    if control == "render-timing":
        parts.append(
            '<test-case fullname="WallstopStudios.DxAudio.Tests.Editor.DspHostTests.RecordDspRenderWallTime(8,&quot;Noise Gate&quot;,False)" result="Passed" duration="0.200">'
            "<output>DxAudio DSP render: Noise Gate, added p95 534.00 us, wall-time reference 426.67 us (over).</output></test-case>"
        )
        parts.append(
            '<test-case fullname="WallstopStudios.DxAudio.Tests.Editor.EditorAllocationTests.MixMonitorMeasuresOnlyTheSelectedPlayersPlayCalls" result="Passed" duration="0.300">'
            "<output>Mix Monitor Play probe over 100000 single-voice plays. Off 230.000 ms. On 299.000 ms.</output></test-case>"
        )
        parts.append(
            '<test-case fullname="WallstopStudios.DxAudio.Tests.Editor.DspDistortionTimingTests.RecordDistortionStageCosts" result="Passed" duration="0.400">'
            "<output>DxAudio Distortion timing: fixed controls, p50 340.00 us.\n"
            "DxAudio Distortion samples: 0,0/15/45,1/25/75,3/350/1050,2/340/1020</output></test-case>"
        )
    parts.append("</test-run>")
    xml = "".join(parts)
    if control == "external-entity":
        xml = '<!DOCTYPE test-run [<!ENTITY control SYSTEM "file:///missing.xml">]>' + xml
    Path(value("-testResults")).write_text(xml, encoding="utf-8")
    if control == "integration-exit" and os.environ.get("DXMESSAGING_VERSION"):
        raise SystemExit(2)
    if control == "broken-analyzer":
        with log.open("a", encoding="utf-8") as stream:
            stream.write("warning CS8032: invalid analyzer\n")
    reported = 2 if control == "completion-failed" else 0
    if drain and control != "missing-drain":
        with log.open("a", encoding="utf-8") as stream:
            stream.write("EditMode started with idleWorkerCount=0, desiredWorkerCount=1.\n")
            if control != "missing-ready":
                stream.write("EditMode ready after 41.215 seconds. Standby: 0.\n")
            stream.write("Testing\n" * 50)
            if control == "busy-drain":
                stream.write("EditMode cleanup failed: worker still importing.\n" + "Shutting down\n" * 50)
                raise SystemExit(3)
            stream.write("EditMode cleanup took 0.615 seconds. Standby: 0.\n")
            receipt = f"Test run completed. Exiting with code {reported}. Import workers idle. Standby: 0.\n"
            if control == "wrong-drain":
                receipt = "Skipped " + receipt
            stream.write(receipt * (2 if control == "duplicate-drain" else 1))
    if control in ("completion-hang", "completion-failed"):
        if not drain:
            with log.open("a", encoding="utf-8") as stream:
                stream.write(f"Test run completed. Exiting with code {reported}. Run completed.\n")
        time.sleep(3 if drain else 20)
        raise SystemExit(0)
    if control == "completion-real-failure":
        if not drain:
            with log.open("a", encoding="utf-8") as stream:
                stream.write("Test run completed. Exiting with code 0 (Ok). Run completed.\n")
        time.sleep(0.65)
        raise SystemExit(9)
    if control == "activation-test-failure":
        with log.open("a", encoding="utf-8") as stream:
            stream.write("[Licensing::Client] Error: Code 20111\n")
        raise SystemExit(4)
elif "-buildTarget" in args:
    if "-quit" not in args:
        raise SystemExit(2)
    if not (project / "DxAudio").is_dir():
        raise SystemExit(1)
    method = value("-executeMethod")
    output = os.environ.get("DXAUDIO_PLAYER_OUTPUT", "")
    target = value("-buildTarget")
    entry = {"WebGL": ".SmokePlayerBuild.WebGl", "Android": ".SmokePlayerBuild.AndroidArmv7"}.get(target)
    if entry is None or not method.endswith(entry):
        raise SystemExit(2)
    if target == "Android":
        # SmokePlayerBuild.AndroidArmv7 writes one APK into the output folder, then its time and its receipt.
        if control == "android-build-error":
            with log.open("a", encoding="utf-8") as stream:
                stream.write("DxAudio Android build error: Android Build Support is not installed.\n")
            raise SystemExit(1)
        if control != "android-missing-apk" and output:
            build = Path(output)
            build.mkdir(parents=True, exist_ok=True)
            apk = build / "DxAudioSmoke.apk"
            if control == "android-not-an-archive":
                apk.write_bytes(b"not a zip")
            else:
                abi = "arm64-v8a" if control == "android-wrong-abi" else "armeabi-v7a"
                runtime = "libmonobdwgc-2.0.so" if control == "android-mono-output" else "libil2cpp.so"
                types = b"SfxPlayer" if control == "android-stripped-runtime" else b"SfxPlayer MusicDuckStack"
                with zipfile.ZipFile(apk, "w") as archive:
                    archive.writestr("AndroidManifest.xml", b"manifest")
                    archive.writestr(f"lib/{abi}/libunity.so", b"unity")
                    archive.writestr(f"lib/{abi}/{runtime}", b"il2cpp")
                    if control != "android-no-metadata":
                        archive.writestr("assets/bin/Data/Managed/Metadata/global-metadata.dat", types)
        with log.open("a", encoding="utf-8") as stream:
            if control != "android-missing-time":
                stream.write("DxAudio Android build took 212.4 s.\n")
            if control != "android-missing-receipt":
                stream.write("DxAudio Android build validation passed.\n")
    elif control != "webgl-missing-receipt":
        if control != "webgl-missing-artifacts" and output:
            build = Path(output)
            (build / "Build").mkdir(parents=True, exist_ok=True)
            (build / "index.html").write_text("<html></html>", encoding="utf-8")
            (build / "Build" / "smoke.wasm").write_bytes(b"wasm")
            if control != "webgl-partial-artifacts":
                (build / "Build" / "smoke.data").write_bytes(b"data")
        with log.open("a", encoding="utf-8") as stream:
            stream.write("DxAudio WebGL build validation passed.\n")
elif control != "missing-receipt":
    if "-runTests" in args or "-quit" not in args:
        raise SystemExit(2)
    if not (project / "Packages/dxaudio.tgz").exists():
        raise SystemExit(1)
    method = value("-executeMethod")
    integration = method.endswith(".RunWithIntegration")
    if integration != bool(os.environ.get("DXMESSAGING_VERSION")):
        raise SystemExit(2)
    with log.open("a", encoding="utf-8") as stream:
        if integration and control != "wrong-player-receipt":
            stream.write("DxAudio integration player script validation passed.\n")
        else:
            stream.write("DxAudio archive and player script validation passed.\n")
raise SystemExit(0)
"""

# The IL2CPP allocation player: it runs the suite and writes the NUnit result the way AllocationPlayerResults.cs does.
FAKE_PLAYER = r"""import os
import sys
from pathlib import Path

args = sys.argv[1:]
control = os.environ.get("CONTROL", "")
if args[:2] != ["-batchmode", "-nographics"] or "-logFile" not in args:
    raise SystemExit(2)
Path(args[args.index("-logFile") + 1]).write_text("Fake IL2CPP player\n" + "player noise\n" * 5, encoding="utf-8")
# The player needs no license, so the validator must not hand it the credentials.
if any(key in os.environ for key in ("UNITY_SERIAL", "UNITY_EMAIL", "UNITY_PASSWORD")):
    raise SystemExit(4)
if control == "il2cpp-no-result":
    raise SystemExit(0)
fixtures = {
    "StructKeyAllocationTests": [
        "The counter sees one allocation in a one-call window",
        "The counter sees allocations in a many-call window",
        "A struct key does not allocate in SfxThrottle.IsReady on a double clock",
    ],
    "DspWarmCacheTests": ["StructKeyCacheHitsStayAllocationFreeAndReuseFreedSlots"],
    "MusicDuckStackTests": ["ReleasingAndClearingWarmedDucksDoesNotAllocate"],
    "DspClockPatternLoopTests": ["WarmedDrumPatternGraphProcessesWithoutAllocations"],
    "DspLiveVoiceCoreTests": ["WarmedLiveAudioPathAllocatesZeroBytesAcrossPumpControlAndCallback"],
    "CrossPlatformTierTests": [
        "Tier2_effect.filter",
        "NonBitExactTierTwoFixturesAreReported",
        "TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound",
    ],
    "AllocationTests": ["PlayingByKeyDoesNotAllocate", "TheProfilerSeesASingleTransientAllocation"],
}
if control == "il2cpp-missing-fixture":
    del fixtures["DspWarmCacheTests"]
if control == "il2cpp-missing-tier-fixture":
    del fixtures["CrossPlatformTierTests"]
if control == "il2cpp-missing-control":
    fixtures["AllocationTests"].remove("TheProfilerSeesASingleTransientAllocation")
if control == "il2cpp-missing-tier-control":
    fixtures["CrossPlatformTierTests"].remove("TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound")
failing_cases = {
    "il2cpp-counter-zero": {
        "The counter sees one allocation in a one-call window": "a counter that misses this allocation would pass every test here Expected: greater than 0 But was: 0",
    },
    "il2cpp-planted": {
        "A struct key does not allocate in SfxThrottle.IsReady on a double clock": "SfxThrottle.IsReady, double clock (1,000 calls) allocated 1000 GC.Alloc samples.",
    },
    "il2cpp-tier-above-bound": {
        "Tier2_effect.filter": 'Tier 2 fixture "effect.filter" exceeded bound 9.537e-007: maxDiff=1.500e-006 at sample 42 (960/960 samples differ, hash=1111111111111111, ref=2222222222222222).',
        "NonBitExactTierTwoFixturesAreReported": 'Fixture "effect.filter" exceeded its Tier 2 bound.',
    },
}.get(control, {})
tier_report = (
    "CrossPlatformTier2: 38/39 bit-exact, 1 non-bit-exact. Non-bit-exact fixtures:\n"
    "  - effect.phaser: hash=1111111111111111 (ref=2222222222222222) diff=12/960 maxDiff=2.235e-007 bound=9.537e-007\n"
)


def suite(kind, name, children, passed, failed, skipped=0):
    result = "Failed" if failed else "Passed"
    counts = f'total="{passed + failed + skipped}" passed="{passed}" failed="{failed}" inconclusive="0" skipped="{skipped}"'
    return f'<test-suite type="{kind}" name="{name}" result="{result}" {counts}>{"".join(children)}</test-suite>'


fixture_parts = []
all_passed = all_failed = all_skipped = 0
for fixture, cases in fixtures.items():
    parts = []
    passed = failed = skipped = 0
    if control == "il2cpp-skipped" and fixture == "DspClockPatternLoopTests":
        # An [Explicit] case is skipped, and its root still passes.
        skipped += 1
        parts.append(f'<test-case name="ExplicitCase" fullname="WallstopStudios.DxAudio.Tests.Editor.{fixture}.ExplicitCase" result="Skipped" label="Explicit" />')
    for case in cases:
        namespace = "WallstopStudios.DxAudio.Tests" if fixture == "CrossPlatformTierTests" else "WallstopStudios.DxAudio.Tests.Editor"
        fullname = f"{namespace}.{fixture}.{case}"
        output = ""
        if case == "NonBitExactTierTwoFixturesAreReported" and control != "il2cpp-missing-tier-report":
            output = f"<output><![CDATA[{tier_report}]]></output>"
        if case in failing_cases:
            failed += 1
            parts.append(f'<test-case name="{case}" fullname="{fullname}" result="Failed">{output}<failure><message><![CDATA[{failing_cases[case]}]]></message></failure></test-case>')
        else:
            passed += 1
            if output:
                parts.append(f'<test-case name="{case}" fullname="{fullname}" result="Passed">{output}</test-case>')
            else:
                parts.append(f'<test-case name="{case}" fullname="{fullname}" result="Passed" />')
    fixture_parts.append(suite("TestFixture", fixture, parts, passed, failed, skipped))
    all_passed += passed
    all_failed += failed
    all_skipped += skipped
assembly = suite("Assembly", "WallstopStudios.DxAudio.Tests.Editor.dll", fixture_parts, all_passed, all_failed, all_skipped)
root = suite("TestSuite", "DxAudioAllocations", [assembly], all_passed, all_failed, all_skipped)
if control == "il2cpp-ignored":
    # NUnit marks the run Skipped when a case is ignored, with no failed case.
    root = root.replace('result="Passed"', 'result="Skipped" label="Ignored" site="Child"', 1)
Path(os.environ["DXAUDIO_PLAYER_RESULTS"]).write_text(root, encoding="utf-8")
if control == "il2cpp-exit-code":
    # The player wrote a passing result, then crashed on the way out.
    raise SystemExit(3)
"""

FAKE_FETCH = '''
import pathlib
import sys
out = pathlib.Path(sys.argv[sys.argv.index("--output-dir") + 1])
for name in ("WallstopStudios.UnityHelpers.Analyzers.dll", "nunit.analyzers.dll"):
    (out / name).write_bytes(b"fake binary")
'''


# A public or internal member or type that a Runtime file declares only under #if UNITY_EDITOR, which no player has.
ACCESSIBLE_DECLARATION = re.compile(r"^\s*(?:\[[^\]]*\]\s*)*(?:(?:public|internal)\s+)(?:(?:static|readonly|sealed|abstract|override|virtual|partial|const|new)\s+)*[\w<>\[\],.? ]*?\b(\w+)\s*(?:<[^>]*>)?\s*(?:\(|=|;|\{|$)")
PRIVATE_NESTED_TYPE = re.compile(r"^\s*(?:\[[^\]]*\]\s*)*private\s+(?:(?:static|readonly|sealed|abstract|partial|new)\s+)*(?:class|struct|interface|enum)\b")


def editor_only_runtime_names(root):
    """Return the names that Runtime declares only inside editor-only #if blocks."""
    inside, outside = set(), set()
    for path in root.rglob("*.cs"):
        masked = lint_atomic_state.mask(path.read_text(encoding="utf-8"))
        editor_blocks = []
        brace_depth = 0
        private_type_depth = None
        entering_private_type = False
        for line in masked.splitlines():
            directive = line.strip()
            if directive.startswith("#if"):
                condition = " ".join(directive[3:].split())
                editor_blocks.append(
                    condition == "UNITY_EDITOR"
                    or condition.startswith("UNITY_EDITOR &&")
                    or condition in ("UNITY_EDITOR || !UNITY_5_3_OR_NEWER", "!UNITY_5_3_OR_NEWER || UNITY_EDITOR")
                )
            elif directive.startswith(("#else", "#elif")):
                editor_blocks[-1] = False
            elif directive.startswith("#endif"):
                editor_blocks.pop()
            else:
                if private_type_depth is None and PRIVATE_NESTED_TYPE.match(line):
                    entering_private_type = True
                if private_type_depth is None and not entering_private_type:
                    match = ACCESSIBLE_DECLARATION.match(line)
                    if match is not None:
                        (inside if any(editor_blocks) else outside).add(match.group(1))
                for character in line:
                    if character == "{":
                        brace_depth += 1
                        if entering_private_type:
                            private_type_depth = brace_depth
                            entering_private_type = False
                    elif character == "}":
                        if private_type_depth == brace_depth:
                            private_type_depth = None
                        brace_depth = max(0, brace_depth - 1)
    return inside - outside


def _classify_editor_condition(condition: str) -> str:
    """Classify a preprocessor condition referencing UNITY_EDITOR as 'positive', 'negated', or 'none'."""
    if not re.search(r"\bUNITY_EDITOR\b", condition):
        return "none"
    if re.search(r"!\s*\(?\s*UNITY_EDITOR\b", condition):
        return "negated"
    return "positive"


def editor_if_block_problems(text):
    """Reject #if/#elif UNITY_EDITOR blocks in player suite sources that lack a non-empty #else or hide tests."""
    masked = lint_atomic_state.mask(text)
    stack = []
    problems = []
    test_attr = re.compile(r"\[[^\]]*\b(?:Unity)?Test(?:Case|CaseSource|Fixture|FixtureSource)?(?:Attribute)?\b", re.DOTALL)
    editor_chunk = []
    editor_chunk_start = 0

    def flush_editor_chunk():
        nonlocal editor_chunk, editor_chunk_start
        if editor_chunk and test_attr.search("\n".join(editor_chunk)):
            problems.append(f"line {editor_chunk_start}: test attribute inside editor-only branch")
        editor_chunk = []
        editor_chunk_start = 0

    for line_number, line in enumerate(masked.splitlines(), start=1):
        directive = line.strip()
        if directive.startswith("#if"):
            flush_editor_chunk()
            kind = _classify_editor_condition(" ".join(directive[3:].split()))
            stack.append(
                {
                    "line": line_number,
                    "needs_else": kind == "positive",
                    "in_editor_branch": kind == "positive",
                    "else_is_editor": kind == "negated",
                    "in_else": False,
                    "else_has_code": False,
                }
            )
        elif directive.startswith("#elif"):
            flush_editor_chunk()
            if stack:
                kind = _classify_editor_condition(" ".join(directive[5:].split()))
                frame = stack[-1]
                frame["in_else"] = False
                if kind == "positive":
                    frame["needs_else"] = True
                    frame["in_editor_branch"] = True
                    frame["else_is_editor"] = False
                elif kind == "negated":
                    frame["in_editor_branch"] = False
                    frame["else_is_editor"] = True
                else:
                    frame["in_editor_branch"] = False
        elif directive.startswith("#else"):
            flush_editor_chunk()
            if stack:
                frame = stack[-1]
                frame["in_else"] = True
                frame["in_editor_branch"] = frame["else_is_editor"]
        elif directive.startswith("#endif"):
            flush_editor_chunk()
            if stack:
                frame = stack.pop()
                if frame["needs_else"] and not frame["else_has_code"]:
                    problems.append(f"line {frame['line']}: #if UNITY_EDITOR without non-empty #else")
        else:
            stripped = line.strip()
            if stripped and stack and stack[-1]["in_else"]:
                stack[-1]["else_has_code"] = True
            if any(frame["in_editor_branch"] for frame in stack):
                if not editor_chunk:
                    editor_chunk_start = line_number
                editor_chunk.append(line)
            else:
                flush_editor_chunk()
    flush_editor_chunk()
    return problems


class UnityRunnerTests(unittest.TestCase):
    def setUp(self):
        directory = tempfile.TemporaryDirectory(prefix="dxaudio unity controls ")
        self.addCleanup(directory.cleanup)
        self.root = Path(directory.name)
        self.fixture = self.root / "checkout"
        self.fixture.mkdir()
        for path in ("Runtime", "Editor", "Tests/Editor", "Samples~/BasicUsage", ".net-tests/UnityValidation"):
            (self.fixture / path).mkdir(parents=True)
        for path in ("Runtime", "Editor", "Tests"):
            (self.fixture / (path + ".meta")).touch()
            (self.fixture / path / (path + ".asmdef")).write_text("{}", encoding="utf-8")
        (self.fixture / "package.json").write_text("{}", encoding="utf-8")
        shutil.copytree(ROOT / "Samples~/Synthesis", self.fixture / "Samples~/Synthesis")
        (self.fixture / ".net-tests" / "prepare_analyzers.py").write_text(FAKE_FETCH, encoding="utf-8")
        for path in (
            "UnityHelpers.ruleset",
            "UnityValidation/ArchiveSmoke.cs",
            "UnityValidation/AnalyzerActivation.cs",
            "UnityValidation/SmokePlayerBuild.cs",
            "UnityValidation/WebGlSmokePlayer.cs",
            "UnityValidation/PlayerBuildErrors.cs",
            "UnityValidation/AllocationPlayerBuild.cs",
            "UnityValidation/AllocationPlayerResults.cs",
        ):
            shutil.copy2(ROOT / ".net-tests" / path, self.fixture / ".net-tests" / path)
        (self.fixture / ".github/scripts").mkdir(parents=True)
        shutil.copy2(ROOT / ".github/scripts/compile_docs_snippets.py", self.fixture / ".github/scripts")
        shutil.copy2(ROOT / "README.md", self.fixture)
        shutil.copytree(ROOT / "Documentation~", self.fixture / "Documentation~")
        self.editor = self.root / "fake-editor.py"
        self.editor.write_text(FAKE_EDITOR, encoding="utf-8")
        shutil.copy2(Path(_fake_lifetime.__file__), self.root)
        (self.root / "fake-player.py").write_text(FAKE_PLAYER, encoding="utf-8")
        self.archive = self.root / "archive.tgz"
        self.archive.touch()

    def run_validation(self, *args, control="", integration="", archive="", summary=""):
        env = {
            **os.environ,
            "RUNNER_TEMP": str(self.root),
            "GITHUB_WORKSPACE": str(self.fixture),
            "UNITY_EDITOR_PATH": str(self.editor),
            "UNITY_VERSION": VERSION,
            "UNITY_TEST_LABEL": "control",
            "UNITY_SERIAL": "dummy-serial",
            "UNITY_EMAIL": "dummy-email",
            "UNITY_PASSWORD": 'dummy password "quoted"',
            "DXMESSAGING_VERSION": integration,
            "DXAUDIO_CONSUMER_ARCHIVE": str(archive),
            "CONTROL": control,
            "LATE_RECEIPT": str(self.root / "late-receipt"),
            "LATE_LOCK": str(self.root / "late.lock"),
            "GITHUB_STEP_SUMMARY": str(summary),
        }
        flags = {
            "-ArchiveSmoke": "--archive-smoke",
            "-IntegrationPlayerSmoke": "--integration-player-smoke",
            "-EditorTimeoutSeconds": "--editor-timeout-seconds",
            "-EditorStallSeconds": "--editor-stall-seconds",
            "-CompletionGraceSeconds": "--completion-grace-seconds",
            "-ActivationRetryBudgetSeconds": "--activation-retry-budget-seconds",
            "-Label": "--label",
            "-DxMessagingVersion": "--dxmessaging-version",
            "-UnityImportArchive": "--unity-import-archive",
        }
        if control == "timeout":
            env["FAKE_CALLS"] = str(self.root / "calls")
        translated = [flags.get(argument, argument) for argument in args]
        output = subprocess.run(
            [sys.executable, str(ROOT / "scripts" / "unity" / "unity_validation.py"), "run", *translated],
            env=env,
            capture_output=True,
            text=True,
            timeout=30,
        )
        return output.returncode, output.stdout + output.stderr

    def concurrent_environment(self, control, extra=None):
        return {
            **os.environ,
            "RUNNER_TEMP": str(self.root),
            "GITHUB_WORKSPACE": str(self.fixture),
            "GITHUB_STEP_SUMMARY": "",
            "UNITY_EDITOR_PATH": str(self.editor),
            "UNITY_VERSION": VERSION,
            "UNITY_SERIAL": "dummy-serial",
            "UNITY_EMAIL": "dummy-email",
            "UNITY_PASSWORD": 'dummy password "quoted"',
            "CONTROL": control,
            "FAKE_CALLS": str(self.root / "calls"),
            "GITHUB_OUTPUT": str(self.root / "github-output"),
            **(extra or {}),
        }

    def start_concurrent(self, *args, control="", extra=None):
        script = str(ROOT / "scripts" / "unity" / "unity_validation.py")
        return subprocess.Popen(
            [sys.executable, script, "concurrent", "--dxmessaging-version", "3.3.0", *args],
            env=self.concurrent_environment(control, extra),
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            encoding="utf-8",
            errors="replace",
        )

    def editor_calls(self):
        # In the order the editors started.
        return [json.loads(path.read_text(encoding="utf-8")) for path in sorted((self.root / "calls").glob("*.json"))]

    def run_concurrent(self, *args, control="", extra=None):
        started = time.monotonic()
        process = self.start_concurrent(*args, control=control, extra=extra)
        log, _ = process.communicate(timeout=90)
        return process.returncode, log, self.editor_calls(), time.monotonic() - started

    def run_to_deadline(self, *args, control):
        # Expire the controller clock with real editors alive. On busy Windows runners the
        # Python workers can take longer to launch than the simulated deadline itself.
        started = time.monotonic()
        log = io.StringIO()
        workers = []
        launch = unity_validation._start

        def start(worker, environment):
            launch(worker, environment)
            workers.append(worker)

        def tick(_seconds):
            if time.monotonic() - started >= 20:
                self.fail(f"Did not reach the expected editor states. {self.editor_calls()}\n{log.getvalue()}")
            projects = [call for call in self.editor_calls() if call["project"]]
            if len(projects) == len(workers) and all(
                worker.exit_code is not None for worker in workers if options.webgl_build and worker.label != "webgl"
            ):
                # Require a poll just before the deadline and termination exactly at it.
                now = clock.monotonic.return_value
                self.assertLess(now, deadline, "The controller waited past its deadline.")
                clock.monotonic.return_value = deadline - 0.001 if now == started else deadline
            else:
                time.sleep(0.05)

        with (
            mock.patch.dict(os.environ, self.concurrent_environment(control)),
            mock.patch.object(sys, "stdout", log),
            mock.patch.object(sys, "stderr", log),
        ):
            options = unity_validation.build_parser().parse_args(
                ["concurrent", "--dxmessaging-version", "3.3.0", *args]
            )
            deadline = started + options.timeout_seconds
            unity_validation.activate(options)
            with (
                mock.patch.object(unity_validation, "activate"),
                mock.patch.object(unity_validation, "_start", side_effect=start),
                mock.patch.object(unity_validation, "time", wraps=time) as clock,
            ):
                clock.monotonic.return_value = started
                clock.sleep.side_effect = tick
                status = unity_validation.concurrent(options)
                self.assertEqual(deadline, clock.monotonic.return_value, log.getvalue())
        return status, log.getvalue(), self.editor_calls(), time.monotonic() - started

    def assert_editors_stopped(self, calls, log, timeout=10):
        deadline = time.monotonic() + timeout
        while True:
            alive = [call["pid"] for call in calls if _fake_lifetime.is_alive(Path(call["marker"]))]
            if not alive or time.monotonic() >= deadline:
                self.assertFalse(alive, log)
                return
            time.sleep(0.1)

    def test_concurrent_runs_activate_once_and_overlap(self):
        # Each fake run waits for the other, so this passes only when both run at the same time.
        summary = self.root / "step-summary"
        status, log, calls, _ = self.run_concurrent(
            "--unity-version", VERSION, "--unity-editor-path", str(self.editor), control="rendezvous",
            extra={
                "UNITY_VERSION": "6000.0.1f1",
                "UNITY_EDITOR_PATH": str(self.root / "missing"),
                "GITHUB_STEP_SUMMARY": str(summary),
            },
        )
        self.assertEqual(0, status, log)
        self.assertEqual([{"project": "", "serial": True, "credentials": True}], [
            {key: call[key] for key in ("project", "serial", "credentials")} for call in calls if not call["project"]
        ])
        # The runs' editors get no credentials at all, on the command line or in their environment.
        projects = sorted((call["project"], call["serial"], call["credentials"]) for call in calls if call["project"])
        self.assertEqual(
            [
                (f"dxaudio-unity-{VERSION}-integration", False, False),
                (f"dxaudio-unity-{VERSION}-no-integration", False, False),
            ],
            projects,
        )
        self.assertIn("Activated the Unity license.", log)
        self.assertIn("::group::no-integration run output", log)
        self.assertIn("::group::integration run output", log)
        self.assertIn("no-integration passed 10 assigned allocation and mix bus cases.", log)
        self.assertIn("integration passed 21 assigned allocation and mix bus cases.", log)
        self.assertEqual(
            {
                f"dxaudio-unity-{VERSION}-no-integration": "!DxAudioAllocationIntegration",
                f"dxaudio-unity-{VERSION}-integration": "!DxAudioAllocationBase",
            },
            {call["project"]: call["category"] for call in calls if call["project"]},
        )
        self.assertIn("Unity compiled the documentation examples.", log)
        headings = [line for line in summary.read_text(encoding="utf-8").splitlines() if line.startswith("### ")]
        self.assertCountEqual(
            [f"### Unity EditMode timings ({VERSION}-{label})" for label in ("integration", "no-integration")],
            headings,
        )
        self.assertNotIn("dummy password", log)
        self.assertNotIn("dummy-serial", log)

    def test_concurrent_runs_build_webgl_and_report_each_outcome(self):
        outputs = self.root / "github-output"
        # Each of the three fake runs waits for the other two, so they must overlap.
        status, log, calls, _ = self.run_concurrent("--webgl-build", control="rendezvous", extra={"FAKE_MEETING": "3"})
        self.assertEqual(0, status, log)
        self.assertEqual(1, sum(1 for call in calls if not call["project"]), log)
        self.assertIn((f"dxaudio-unity-{VERSION}-webgl", False), [(call["project"], call["serial"]) for call in calls])
        self.assertEqual([False, False, False], [call["credentials"] for call in calls if call["project"]])
        self.assertTrue((self.root / f"dxaudio-results-{VERSION}-webgl" / "webgl-build" / "index.html").is_file())
        self.assertIn("::group::webgl run output", log)
        self.assertEqual(
            ["no-integration=success", "integration=success", "webgl=success"],
            outputs.read_text(encoding="utf-8").splitlines(),
        )
        outputs.unlink()
        # The WebGL lane is optional, so its failure leaves the command green and fails only its output.
        status, log, _, _ = self.run_concurrent("--webgl-build", control="webgl-missing-artifacts")
        self.assertEqual(0, status, log)
        self.assertIn("::warning::The webgl WebGL build run failed (1).", log)
        self.assertIn("Unity WebGL build log tail (redacted):", log)
        self.assertNotIn("::error::The integration", log)
        self.assertIn("webgl=failure", outputs.read_text(encoding="utf-8").splitlines())
        self.assertIn("integration=success", outputs.read_text(encoding="utf-8").splitlines())

    def test_concurrent_rejects_a_missing_allocation_case_even_when_nunit_passes(self):
        status, log, _, _ = self.run_concurrent(control="lost-probe")
        self.assertEqual(1, status, log)
        self.assertIn("GraphAuditionMetersAndSpectrumDoNotAllocateAtFullCapacity", log)
        self.assertIn("::error::The integration EditMode run failed", log)

    def test_concurrent_reports_one_log_tail_on_editor_exit_two(self):
        summary = self.root / "summary"
        extra = {"FAKE_LOG_TEXT": "Unique compiler diagnostic.\n", "GITHUB_STEP_SUMMARY": str(summary)}
        status, log, _, _ = self.run_concurrent(control="integration-exit", extra=extra)
        self.assertEqual(1, status, log)
        self.assertIn("Unity failed with exit code 2", log)
        self.assertEqual(1, log.count("Unique compiler diagnostic."), log)
        self.assertEqual(1, log.count("Unity EditMode failures:"), log)
        self.assertIn(f"### Unity EditMode timings ({VERSION}-integration)", summary.read_text(encoding="utf-8"))

    def test_concurrent_protects_all_stops_and_fails_when_one_cannot_stop(self):
        # Both tests succeeded. The first editor alone fails to stop.
        numbers = [signal.SIGINT, signal.SIGTERM]
        if sys.platform == "win32":
            numbers.append(signal.SIGBREAK)
        previous = [signal.getsignal(number) for number in numbers]
        cleanup = []

        def finish(worker, _environment):
            worker.exit_code = 0

        def stop(worker):
            cleanup.append((worker.label, [signal.getsignal(number) for number in numbers]))
            return worker.label == "integration"

        options = unity_validation.build_parser().parse_args(
            ["concurrent", "--unity-version", VERSION, "--dxmessaging-version", "3.3.0"]
        )
        with (
            mock.patch.dict(os.environ, {"GITHUB_OUTPUT": ""}),
            mock.patch.object(unity_validation, "require_editor", return_value=self.root),
            mock.patch.object(unity_validation, "activate"),
            mock.patch.object(unity_validation, "_start", side_effect=finish),
            mock.patch.object(unity_validation, "_stop", side_effect=stop),
        ):
            status = unity_validation.concurrent(options)
        self.assertEqual(1, status)
        ignored = [signal.SIG_IGN] * len(numbers)
        self.assertEqual([("no-integration", ignored), ("integration", ignored)], cleanup)
        self.assertEqual(previous, [signal.getsignal(number) for number in numbers])

    @unittest.skipIf(sys.platform == "win32", "POSIX process groups")
    def test_forced_stop_cannot_certify_editor_cleanup(self):
        # The worker ignores SIGINT. Even after it dies, the editor has a separate session.
        process = mock.Mock(pid=os.getpgrp() + 1)
        process.poll.return_value = None
        process.wait.side_effect = [subprocess.TimeoutExpired("run", 10), -signal.SIGKILL]
        worker = unity_validation.Worker("integration", [], self.root / "run.log", process=process)
        editor = process.pid + 1
        with (
            mock.patch.object(unity_validation, "_children", return_value=[editor]),
            mock.patch.object(os, "getpgid", side_effect=lambda pid: pid),
            mock.patch.object(os, "killpg") as kill,
            mock.patch("sys.stdout", new_callable=io.StringIO) as output,
        ):
            stopped = unity_validation._stop(worker)
        self.assertFalse(stopped)
        self.assertIn("Editor exit unknown", output.getvalue())
        self.assertEqual(
            [mock.call(process.pid, signal.SIGINT), mock.call(editor, signal.SIGKILL), mock.call(process.pid, signal.SIGKILL)],
            kill.call_args_list,
        )

    def test_concurrent_reports_the_run_that_failed(self):
        # The fake log holds a credential, and the log and results hold a character that the
        # Windows ANSI code page encodes differently from UTF-8.
        extra = {
            "PYTHONIOENCODING": "cp1252",
            "FAKE_LOG_TEXT": 'Unity said café to dummy password "quoted".\n',
            "FAKE_FIXTURE": "AnalyzerFixturesé",
        }
        status, log, _, _ = self.run_concurrent(control="missing-integration", extra=extra)
        self.assertEqual(1, status, log)
        self.assertIn("::error::The integration EditMode run failed (1).", log)
        self.assertNotIn("::error::The no-integration", log)
        self.assertIn("do not match the expected DxMessaging test state", log)
        self.assertIn("Unity EditMode log tail (redacted):", log)
        self.assertIn("Unity EditMode failures:", log)
        self.assertIn("Unity said café to [REDACTED].", log)
        self.assertNotIn("\ufffd", log)
        self.assertNotIn("dummy password", log)

    @unittest.skipIf(sys.platform == "win32", "POSIX signals")
    def test_concurrent_stops_every_editor_on_sigterm(self):
        # The first case stops the activation, the second the two runs.
        for extra, editors in (({"FAKE_ACTIVATION_STALL": "1"}, 1), ({}, 3)):
            with self.subTest(editors=editors):
                shutil.rmtree(self.root / "calls", ignore_errors=True)
                process = self.start_concurrent(control="stall", extra=extra)
                deadline = time.monotonic() + 30
                while len(self.editor_calls()) < editors and time.monotonic() < deadline:
                    time.sleep(0.1)
                self.assertEqual(editors, len(self.editor_calls()))
                process.send_signal(signal.SIGTERM)
                log, _ = process.communicate(timeout=60)
                self.assertNotEqual(0, process.returncode, log)
                self.assert_editors_stopped(self.editor_calls(), log)
                if editors == 3:
                    self.assertIn("::group::integration run output", log)

    def test_concurrent_runs_need_the_activation(self):
        status, log, calls, _ = self.run_concurrent("--activation-retry-budget-seconds", "0", control="activation-refused")
        self.assertEqual(1, status, log)
        self.assertIn("Unity could not activate its license", log)
        self.assertEqual([""], [call["project"] for call in calls])
        self.assertFalse(list(self.root.glob("dxaudio-unity-*")))

    def test_concurrent_runs_stop_their_editors_at_the_time_limit(self):
        status, log, calls, seconds = self.run_to_deadline("--timeout-seconds", "3", control="stall")
        self.assertEqual(1, status, log)
        self.assertLess(seconds, 20, log)
        self.assertIn("::error::The Unity runs did not end within 3.0 s", log)
        self.assertEqual(2, len([call for call in calls if call["project"]]), log)
        outputs = (self.root / "github-output").read_text(encoding="utf-8").splitlines()
        self.assertEqual(["no-integration=failure", "integration=failure"], outputs)
        self.assert_editors_stopped(calls, log)

    def test_shutdown_check_ignores_a_reused_process_id(self):
        env = {**os.environ, "FAKE_CALLS": str(self.root / "calls"), "CONTROL": "wait-for-eof"}
        command = [sys.executable, str(self.editor), "-logFile", str(self.root / "activation.log")]
        # On Windows the interpreter launcher can have a different PID. Closing stdin
        # releases the fake editor itself, even when an intermediate process waits for it.
        with subprocess.Popen(command, env=env, stdin=subprocess.PIPE) as activation:
            deadline = time.monotonic() + 10
            while not self.editor_calls() and time.monotonic() < deadline:
                time.sleep(0.05)
            calls = self.editor_calls()
            self.assertEqual(1, len(calls))
            with self.assertRaisesRegex(AssertionError, str(calls[0]["pid"])):
                self.assert_editors_stopped(calls, "the original editor is alive", timeout=0)
        self.assertEqual(0, activation.returncode)
        # Simulate an unrelated live process receiving the dead editor's numeric ID.
        calls[0]["pid"] = os.getpid()
        self.assert_editors_stopped(calls, "the original editor exited")
        Path(calls[0]["marker"]).unlink()
        with self.assertRaises(FileNotFoundError):
            self.assert_editors_stopped(calls, "missing evidence")

    def test_a_late_webgl_build_fails_only_its_lane(self):
        status, log, calls, _ = self.run_to_deadline("--webgl-build", "--timeout-seconds", "5", control="webgl-stall")
        self.assertEqual(0, status, log)
        self.assertIn("::warning::The Unity runs did not end within 5.0 s", log)
        self.assertIn("::warning::The webgl WebGL build run did not end.", log)
        self.assertNotIn("::error::", log)
        outputs = (self.root / "github-output").read_text(encoding="utf-8").splitlines()
        self.assertEqual(["no-integration=success", "integration=success", "webgl=failure"], outputs)
        self.assertIn(f"dxaudio-unity-{VERSION}-webgl", [call["project"] for call in calls], log)
        self.assert_editors_stopped(calls, log)

    def test_an_activated_run_needs_an_active_license(self):
        status, log = self.run_validation("--activated")
        self.assertEqual(1, status, log)
        self.assertIn("Unity failed with exit code 3", log)
        (self.root / "license").write_text("active", encoding="utf-8")
        status, log = self.run_validation("--activated")
        self.assertEqual(0, status, log)

    def assert_documentation_assemblies(self, project, *, analysis, integration):
        docs = project / "Assets/DocSnippets"
        runtime = json.loads((docs / "DocSnippets.asmdef").read_text(encoding="utf-8"))
        self.assertEqual(runtime["name"], "WallstopStudios.DxAudio.Documentation.Validation")
        references = ["WallstopStudios.DxAudio", "WallstopStudios.DxAudio.Components"]
        if integration:
            references.extend(["WallstopStudios.DxAudio.Integration.DxMessaging", "WallstopStudios.DxMessaging"])
        self.assertCountEqual(runtime["references"], references)
        self.assertFalse(runtime.get("includePlatforms"))
        self.assertEqual((docs / "DocSnippetDialogueMessages.cs").exists(), integration)
        editor = docs / "Editor"
        self.assertEqual(
            json.loads((editor / "DocSnippets.Editor.asmdef").read_text(encoding="utf-8")),
            {
                "name": "WallstopStudios.DxAudio.Documentation.Editor.Validation",
                "references": ["WallstopStudios.DxAudio", "WallstopStudios.DxAudio.Editor"],
                "includePlatforms": ["Editor"],
            },
        )
        for folder, guide in ((docs, "quickstart.md"), (editor, "editor-tools.md")):
            sources = [path.read_text(encoding="utf-8") for path in folder.glob("DocSnippet*.cs")]
            self.assertTrue(any(guide in source for source in sources), guide)
            for policy in ("csc.rsp", "WarningsAsErrors.ruleset"):
                self.assertEqual((folder / policy).is_file(), analysis, folder / policy)

    def test_stage_applies_analyzers_only_to_disposable_package(self):
        status, log = self.run_validation()
        self.assertEqual(status, 0, log)
        project = self.root / f"dxaudio-unity-{VERSION}-control"
        staged = project / "DxAudio"
        self.assertEqual(len(list(staged.rglob("WarningsAsErrors.ruleset"))), 3)
        self.assertIn("RoslynAnalyzer", (staged / "Runtime/WallstopStudios.UnityHelpers.Analyzers.dll.meta").read_text())
        self.assertFalse(list(self.fixture.rglob("*.dll")))
        self.assert_documentation_assemblies(project, analysis=True, integration=False)
        self.assertIn("Unity compiled the documentation examples.", log)

    def test_editor_snippets_leave_no_sources_in_the_core_project(self):
        guide = self.fixture / "Documentation~/control.md"
        guide.write_text(
            "<!-- snippet: editor statements SfxCue cue -->\n\n"
            "```cs\nDxAudioValidation.Validate(cue, BuildTarget.WebGL);\n```\n\n_Snippet compiled in CI._\n",
            encoding="utf-8",
        )
        output = self.root / "Example output"
        command = [sys.executable, str(self.fixture / ".github/scripts/compile_docs_snippets.py"), "--output", str(output)]
        subprocess.run([*command, "--target", "unity", "--with-integration"], check=True)
        scripts = [path.read_text(encoding="utf-8") for path in (output / "Editor").glob("*.cs")]
        example = next(source for source in scripts if "control.md" in source)
        self.assertIn('#line 4 "', example)
        self.assertIn("using UnityEditor;", example)
        self.assertIn("using WallstopStudios.DxAudio.Editor;", example)
        self.assertNotIn("MonoBehaviour", example)
        self.assertFalse(any("control.md" in path.read_text(encoding="utf-8") for path in output.glob("*.cs")))
        subprocess.run([*command, "--target", "core"], check=True)
        self.assertFalse(list((output / "Editor").glob("*.cs")))
        self.assertFalse((output / "DocSnippetDialogueMessages.cs").exists())
        self.assertTrue(list(output.glob("DocSnippet[0-9]*.cs")))

    def test_affected_editor_requires_a_single_passing_refresh_check(self):
        for integration in ("", "3.3.0"):
            for control in ("", "missing-refresh", "skipped-refresh", "duplicate-refresh"):
                with self.subTest(integration=integration, control=control):
                    status, log = self.run_validation("--unity-version", "6000.5.2f1", integration=integration, control=control)
                    if control:
                        self.assertEqual(1, status, log)
                        self.assertIn("AssetRefreshStaysInProcessOnTheEditorAffectedByTheShutdownCrash control.", log)
                    else:
                        self.assertEqual(0, status, log)
                        self.assertIn("Unity confirmed in-process asset refresh", log)

    def test_affected_editor_requires_one_finished_test_job_with_idle_workers(self):
        for integration in ("", "3.3.0"):
            for control in ("missing-ready", "missing-drain", "duplicate-drain", "wrong-drain"):
                with self.subTest(integration=integration, control=control):
                    status, log = self.run_validation("--unity-version", "6000.5.2f1", integration=integration, control=control)
                    self.assertEqual(1, status, log)
                    self.assertIn("import worker shutdown", log)

        for control, expected, origin, code in (
            ("completion-hang", "import worker shutdown", "completion-grace", 0),
            ("completion-failed", "Unity failed with exit code 2", "completion-grace", 2),
            ("completion-real-failure", "Unity failed with exit code 9", "process-exit", 9),
            ("busy-drain", "EditMode cleanup failed: worker still importing.", "process-exit", 3),
        ):
            with self.subTest(control=control):
                status, log = self.run_validation("--unity-version", "6000.5.2f1", "-CompletionGraceSeconds", "1", control=control)
                self.assertEqual(1, status, log)
                self.assertIn(expected, log)
                observation = self.process_observation("6000.5.2f1")
                self.assertEqual(origin, observation["Origin"])
                self.assertEqual(code, observation["ExitCode"])
                self.assertIn("EditMode started with idleWorkerCount=0, desiredWorkerCount=1.", log)

    def test_affected_editor_keeps_both_filters_until_shutdown(self):
        status, log, calls, _ = self.run_concurrent("--unity-version", "6000.5.2f1", control="rendezvous")
        self.assertEqual(0, status, log)
        self.assertCountEqual(
            ["!DxAudioAllocationIntegration", "!DxAudioAllocationBase"],
            [call["category"] for call in calls if call["project"]],
        )
        self.assertEqual(2, log.count("Unity confirmed import worker shutdown"), log)
        self.assertEqual(2, log.count("EditMode started with idleWorkerCount=0, desiredWorkerCount=1."), log)
        self.assertEqual(2, log.count("EditMode ready after 41.215 seconds. Standby: 0."), log)
        self.assertEqual(2, log.count("EditMode cleanup took 0.615 seconds. Standby: 0."), log)
        self.assert_editors_stopped(calls, log)

    def test_affected_editor_requires_both_play_mode_transitions(self):
        for name in ("transport", "meter"):
            for action in ("missing", "duplicate", "skipped"):
                with self.subTest(name=name, action=action):
                    status, log = self.run_validation("--unity-version", "6000.5.2f1", control=f"{action}-{name}")
                    if name == "meter" and action == "skipped":
                        self.assertEqual(0, status, log)
                    else:
                        self.assertEqual(1, status, log)
                        self.assertIn("MixMonitorNativeAudioTests", log)

    def test_lost_analyzer_or_integration_evidence_fails(self):
        status, log = self.run_validation(integration="3.3.0")
        self.assertEqual(0, status, log)
        self.assert_documentation_assemblies(self.root / f"dxaudio-unity-{VERSION}-control", analysis=True, integration=True)
        cases = (
            ("missing-activation", "", "AllExpectedAssembliesUseThePinnedAnalyzers control."),
            ("wrong-scope", "", "AllExpectedAssembliesUseThePinnedAnalyzers control."),
            ("missing-reference-graph", "", "AssemblyDefinitionsMatchTheCompilerReferenceGraph control."),
            ("broken-analyzer", "", "reported an analyzer load failure"),
            ("missing-integration", "3.3.0", "do not match the expected DxMessaging test state"),
            ("empty-integration", "3.3.0", "do not match the expected DxMessaging test state"),
            ("mismatched-integration-count", "3.3.0", "do not match the expected DxMessaging test state"),
            ("contradictory-result", "", "does not account for each test"),
            ("external-entity", "", "DtdProcessing"),
            ("invalid-duration", "", "missing or invalid duration"),
            ("missing-docs-assembly", "", "Unity did not compile the documentation examples"),
            ("missing-editor-docs", "3.3.0", "Unity did not compile the documentation examples in WallstopStudios.DxAudio.Documentation.Editor.Validation"),
            ("empty-editor-docs", "", "Unity did not compile the documentation examples"),
            ("missing-example", "3.3.0", "Documentation examples changed"),
            ("wrong-docs-platform", "", "Unexpected documentation assembly settings"),
        )
        for control, integration, expected in cases:
            with self.subTest(control=control):
                status, log = self.run_validation(control=control, integration=integration)
                self.assertNotEqual(status, 0, log)
                self.assertIn(expected, log)

    def test_webgl_build_requires_receipt_and_artifacts(self):
        status, log = self.run_validation("--webgl-build")
        self.assertEqual(status, 0, log)
        project = self.root / f"dxaudio-unity-{VERSION}-control"
        self.assertTrue((project / "Assets/Editor/SmokePlayerBuild.cs").is_file())
        self.assertTrue((project / "Assets/Editor/PlayerBuildErrors.cs").is_file())
        self.assertTrue((project / "Assets/WebGlSmokePlayer.cs").is_file())
        sample = ROOT / "Samples~/Synthesis"
        staged = project / "Assets/Samples/Synthesis"
        for source in sample.rglob("*"):
            if source.is_file():
                self.assertEqual((staged / source.relative_to(sample)).read_bytes(), source.read_bytes())
        manifest = json.loads((project / "Packages/manifest.json").read_text(encoding="utf-8-sig"))
        self.assertNotIn("testables", manifest)
        self.assertNotIn("com.unity.test-framework", manifest["dependencies"])
        self.assertEqual(
            manifest["dependencies"]["com.wallstop-studios.dxaudio"], "file:../DxAudio"
        )
        build = self.root / f"dxaudio-results-{VERSION}-control" / "webgl-build"
        self.assertTrue((build / "index.html").is_file())
        self.assertTrue(list(build.rglob("*.wasm")), "the build inventory needs a wasm artifact")
        self.assertTrue(list(build.rglob("*.data")), "the build inventory needs a data artifact")
        self.assertIn("WebGL build inventory:", log)
        self.assertFalse(
            (self.root / f"dxaudio-results-{VERSION}-control" / "editmode-results.xml").exists()
        )
        self.assertTrue(
            (self.root / f"dxaudio-results-{VERSION}-control" / "webgl.log").is_file()
        )
        for control, expected in (
            ("webgl-missing-receipt", "did not emit the expected WebGL build validation receipt"),
            ("webgl-missing-artifacts", "did not produce an index.html for the WebGL build"),
            ("webgl-partial-artifacts", "The WebGL build is missing its data artifact."),
        ):
            with self.subTest(control=control):
                status, log = self.run_validation("--webgl-build", control=control)
                self.assertNotEqual(status, 0, log)
                self.assertIn(expected, log)
        for arguments, expected in (
            (("--webgl-build", "--archive-smoke"), "The WebGL build runs on its own"),
            (("--webgl-build", "--integration-player-smoke"), "The WebGL build runs on its own"),
            (("--webgl-build", "--dxmessaging-version", "3.3.0"), "The WebGL build runs on its own"),
        ):
            with self.subTest(arguments=arguments):
                status, log = self.run_validation(*arguments, archive=self.archive)
                self.assertNotEqual(status, 0, log)
                self.assertIn(expected, log)

    def test_android_build_requires_an_il2cpp_apk_for_armeabi_v7a_alone(self):
        status, log = self.run_validation("--android-build")
        self.assertEqual(status, 0, log)
        project = self.root / f"dxaudio-unity-{VERSION}-control"
        for path in ("Assets/Editor/SmokePlayerBuild.cs", "Assets/Editor/PlayerBuildErrors.cs", "Assets/WebGlSmokePlayer.cs"):
            self.assertTrue((project / path).is_file(), path)
        manifest = json.loads((project / "Packages/manifest.json").read_text(encoding="utf-8-sig"))
        self.assertNotIn("testables", manifest)
        self.assertEqual("file:../DxAudio", manifest["dependencies"]["com.wallstop-studios.dxaudio"])
        results = self.root / f"dxaudio-results-{VERSION}-control"
        self.assertTrue((results / "android-build/DxAudioSmoke.apk").is_file())
        self.assertTrue((results / "android.log").is_file())
        self.assertFalse((results / "editmode-results.xml").exists())
        self.assertIn("DxAudio Android build took 212.4 s.", log)
        self.assertRegex(log, r"Android build editor time: [0-9]+ s\.")
        self.assertRegex(
            log,
            r"Android build: DxAudioSmoke\.apk [0-9]+ byte\(s\); lib/armeabi-v7a/libil2cpp\.so 6 byte\(s\); "
            r"assets/bin/Data/Managed/Metadata/global-metadata\.dat 24 byte\(s\), with MusicDuckStack\.",
        )
        for control, expected in (
            ("android-build-error", "DxAudio Android build error: Android Build Support is not installed."),
            ("android-missing-receipt", "did not emit the expected Android build validation receipt"),
            ("android-missing-apk", "The Android build wrote no DxAudioSmoke.apk"),
            ("android-not-an-archive", "The Android build's DxAudioSmoke.apk is not an archive"),
            ("android-wrong-abi", "The Android build holds native code for arm64-v8a, not armeabi-v7a alone."),
            ("android-mono-output", "The Android build has no lib/armeabi-v7a/libil2cpp.so, so Unity did not build it with IL2CPP."),
            ("android-missing-time", "The Android build did not log its build time."),
            ("android-no-metadata", "The Android build holds 0 Metadata/global-metadata.dat file(s), not one."),
            ("android-stripped-runtime", "IL2CPP metadata has no MusicDuckStack, so IL2CPP did not convert the whole DxAudio runtime."),
        ):
            with self.subTest(control=control):
                status, log = self.run_validation("--android-build", control=control)
                self.assertNotEqual(status, 0, log)
                self.assertIn(expected, log)
        for arguments, expected in (
            (("--android-build", "--webgl-build"), "Pass one player build"),
            (("--android-build", "--il2cpp-allocations"), "Pass one player build"),
            (("--android-build", "--archive-smoke"), "The Android build runs on its own"),
            (("--android-build", "--dxmessaging-version", "3.3.0"), "The Android build runs on its own"),
            (("--android-build", "--with-unity-helpers"), "Unity Helpers validation requires EditMode"),
        ):
            with self.subTest(arguments=arguments):
                status, log = self.run_validation(*arguments, archive=self.archive)
                self.assertNotEqual(status, 0, log)
                self.assertIn(expected, log)

    def stage_allocation_suite(self):
        # The real suite sources and test assembly definition, plus sources that the player must not hold.
        tests = self.fixture / "Tests/Editor"
        shutil.copy2(ROOT / "Tests/Editor/WallstopStudios.DxAudio.Tests.Editor.asmdef", tests)
        for name in (*unity_validation.ALLOCATION_SUITE, "Unity/EditorAllocationTests.cs", "Integrations/DxMessaging/SfxPlayerMessagingTests.cs"):
            (tests / name).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy2(ROOT / "Tests/Editor" / name, tests / name)

    @unittest.skipIf(os.name == "nt", "The fake IL2CPP player is a script that runs through its shebang line.")
    def test_il2cpp_allocations_build_the_suite_into_a_player_and_judge_its_result(self):
        self.stage_allocation_suite()
        status, log = self.run_validation("--il2cpp-allocations")
        self.assertEqual(status, 0, log)
        project = self.root / f"dxaudio-unity-{VERSION}-control"
        rig = project / "Assets/DxAudioAllocations"
        for path in ("Editor/AllocationPlayerBuild.cs", "Editor/PlayerBuildErrors.cs", "Player/AllocationPlayerResults.cs", "link.xml"):
            self.assertTrue((rig / path).is_file(), path)
        name = "WallstopStudios.DxAudio.Validation.Allocations"
        editor = json.loads((rig / f"Editor/{name}.Editor.asmdef").read_text(encoding="utf-8"))
        player = json.loads((rig / f"Player/{name}.asmdef").read_text(encoding="utf-8"))
        self.assertEqual((["Editor"], ["UnityEngine.TestRunner", "UnityEditor.TestRunner"]), (editor["includePlatforms"], editor["references"]))
        self.assertEqual(([], ["UnityEngine.TestRunner"]), (player["includePlatforms"], player["references"]))
        self.assertIn(f'<assembly fullname="{name}" preserve="all" />', (rig / "link.xml").read_text(encoding="utf-8"))
        # The player holds the suite alone, in a test assembly that keeps its name and drops every editor reference.
        tests = project / "DxAudio/Tests/Editor"
        self.assertEqual(sorted(unity_validation.ALLOCATION_SUITE), sorted(path.relative_to(tests).as_posix() for path in tests.rglob("*.cs")))
        definition = json.loads((tests / "WallstopStudios.DxAudio.Tests.Editor.asmdef").read_text(encoding="utf-8"))
        self.assertEqual("WallstopStudios.DxAudio.Tests.Editor", definition["name"])
        self.assertEqual(([], ["UnityEngine.TestRunner", "WallstopStudios.DxAudio"]), (definition["includePlatforms"], definition["references"]))
        self.assertEqual(["UNITY_INCLUDE_TESTS"], definition["defineConstraints"])
        manifest = json.loads((project / "Packages/manifest.json").read_text(encoding="utf-8-sig"))
        self.assertEqual(["com.wallstop-studios.dxaudio"], manifest["testables"])
        self.assertEqual("file:../DxAudio", manifest["dependencies"]["com.wallstop-studios.dxaudio"])
        results = self.root / f"dxaudio-results-{VERSION}-control"
        for path in ("il2cpp-build/GameAssembly.dll", "il2cpp.log", "il2cpp-player.log", "il2cpp-results.xml"):
            self.assertTrue((results / path).is_file(), path)
        self.assertFalse((results / "editmode-results.xml").exists())
        self.assertIn("DxAudio IL2CPP build took 12.5 s.", log)
        self.assertRegex(log, r"IL2CPP build editor time: [0-9]+ s\.")
        self.assertRegex(log, r"IL2CPP allocation player time: [0-9]+ s\.")
        self.assertIn("IL2CPP allocation suite: 12 case(s) passed in 7 fixture(s), with 4 positive control(s).", log)
        self.assertIn("CrossPlatformTier2: 38/39 bit-exact, 1 non-bit-exact. Non-bit-exact fixtures:", log)
        self.assertIn(
            "  - effect.phaser: hash=1111111111111111 (ref=2222222222222222) diff=12/960 maxDiff=2.235e-007 bound=9.537e-007",
            log,
        )
        for control, expected in (
            ("il2cpp-missing-receipt", "did not emit the expected IL2CPP build validation receipt"),
            ("il2cpp-mono-output", "The IL2CPP build has no GameAssembly.dll"),
            ("il2cpp-build-error", "DxAudio IL2CPP build error: Currently selected scripting backend (IL2CPP) is not installed."),
            ("il2cpp-no-result", "The IL2CPP allocation player wrote no result (exit code 0)."),
            ("il2cpp-counter-zero", "StructKeyAllocationTests.The counter sees one allocation in a one-call window: a counter that misses"),
            ("il2cpp-planted", "SfxThrottle.IsReady, double clock (1,000 calls) allocated 1000 GC.Alloc samples."),
            ("il2cpp-tier-above-bound", 'Tier 2 fixture "effect.filter" exceeded bound 9.537e-007'),
            ("il2cpp-missing-fixture", "The IL2CPP allocation player ran no DspWarmCacheTests case."),
            ("il2cpp-missing-tier-fixture", "The IL2CPP allocation player ran no CrossPlatformTierTests case."),
            ("il2cpp-missing-control", "did not pass its positive control: TheProfilerSeesASingleTransientAllocation"),
            (
                "il2cpp-missing-tier-control",
                "did not pass its positive control: TierTwoEvaluatorRejectsChangesAboveBoundAndNamesNonBitExactWithinBound",
            ),
            (
                "il2cpp-missing-tier-report",
                "The IL2CPP allocation player did not report its CrossPlatformTier2 non-bit-exact summary.",
            ),
            ("il2cpp-ignored", "The IL2CPP allocation player failed 0 case(s); the run result is Skipped Ignored Child."),
            ("il2cpp-skipped", "The IL2CPP allocation player skipped 1 case(s); every suite case must run."),
            ("il2cpp-exit-code", "The IL2CPP allocation player passed its cases but exited with code 3."),
        ):
            with self.subTest(control=control):
                status, log = self.run_validation("--il2cpp-allocations", control=control)
                self.assertNotEqual(status, 0, log)
                self.assertIn(expected, log)
        for control, failed_count in (("il2cpp-counter-zero", 1), ("il2cpp-planted", 1), ("il2cpp-tier-above-bound", 2)):
            with self.subTest(control=control):
                status, log = self.run_validation("--il2cpp-allocations", control=control)
                self.assertIn(
                    f"The IL2CPP allocation player failed {failed_count} case(s); the run result is Failed.",
                    log,
                )
                if control == "il2cpp-tier-above-bound":
                    self.assertIn("CrossPlatformTier2: 38/39 bit-exact, 1 non-bit-exact. Non-bit-exact fixtures:", log)
        status, log = self.run_validation("--il2cpp-allocations", control="il2cpp-missing-tier-control")
        self.assertNotEqual(status, 0, log)
        self.assertIn("CrossPlatformTier2: 38/39 bit-exact, 1 non-bit-exact. Non-bit-exact fixtures:", log)
        for arguments, expected in (
            (("--il2cpp-allocations", "--webgl-build"), "Pass one player build"),
            (("--il2cpp-allocations", "--archive-smoke"), "The IL2CPP build runs on its own"),
            (("--il2cpp-allocations", "--dxmessaging-version", "3.3.0"), "The IL2CPP build runs on its own"),
            (("--il2cpp-allocations", "--with-unity-helpers"), "Unity Helpers validation requires EditMode"),
        ):
            with self.subTest(arguments=arguments):
                status, log = self.run_validation(*arguments, archive=self.archive)
                self.assertNotEqual(status, 0, log)
                self.assertIn(expected, log)

    def test_the_allocation_suite_compiles_without_the_editor_assembly(self):
        # Only a licensed run compiles the player, so the suite's sources are checked here.
        editor_only = editor_only_runtime_names(ROOT / "Runtime")
        self.assertIn("TryAttachPeakTap", editor_only, "the scan must see the members that only the editor compiles")
        self.assertIn("StereoPeakTap", editor_only, "the scan must see core taps compiled only off players")
        self.assertIn("DspGraphMeterTap", editor_only, "the scan must see graph taps compiled only off players")
        self.assertNotIn("Write", editor_only, "private nested-type members must not leak into editor_only")
        for name in unity_validation.ALLOCATION_SUITE:
            text = (ROOT / "Tests/Editor" / name).read_text(encoding="utf-8")
            for symbol in ("UnityEditor", "DxAudio.Editor"):
                self.assertNotIn(symbol, text, name)
            self.assertEqual([], editor_if_block_problems(text), name)
            self.assertEqual([], sorted(member for member in editor_only if re.search(rf"\b{member}\b", text)), name)
        self.assertEqual(
            (
                "StructKeyAllocationTests",
                "MusicDuckStackTests",
                "DspWarmCacheTests",
                "DspClockPatternLoopTests",
                "DspLiveVoiceCoreTests",
                "CrossPlatformTierTests",
                "AllocationTests",
            ),
            unity_validation.ALLOCATION_FIXTURES,
        )

    def test_editor_if_block_check_rejects_editor_only_tests_and_missing_else(self):
        self.assertEqual([], editor_if_block_problems("#if UNITY_EDITOR\nfloat x = 2f;\n#else\nfloat x = 1f;\n#endif\n"))
        self.assertEqual([], editor_if_block_problems("#if !UNITY_EDITOR\n[Test]\npublic void PlayerOnly() {}\n#endif\n"))
        self.assertTrue(editor_if_block_problems("#if UNITY_EDITOR\nfloat x = 2f;\n#endif\n"))
        self.assertTrue(editor_if_block_problems("#if UNITY_EDITOR\nfloat x = 2f;\n#else\n#endif\n"))
        self.assertTrue(editor_if_block_problems("#if FOO\nint a = 1;\n#elif UNITY_EDITOR\nint a = 2;\n#endif\n"))
        self.assertTrue(editor_if_block_problems("#if UNITY_EDITOR\n[Test]\npublic void EditorOnly() {}\n#else\nint a = 1;\n#endif\n"))
        self.assertTrue(editor_if_block_problems("#if !UNITY_EDITOR\nint a = 1;\n#else\n[Test]\npublic void EditorOnly() {}\n#endif\n"))
        self.assertTrue(editor_if_block_problems("#if UNITY_EDITOR\n[UnityTest]\npublic IEnumerator EditorOnly() { yield break; }\n#else\nint a = 1;\n#endif\n"))
        self.assertTrue(editor_if_block_problems('#if UNITY_EDITOR\n[NUnit.Framework.Test]\npublic void EditorOnly() {}\n#else\nint a = 1;\n#endif\n'))
        self.assertTrue(editor_if_block_problems('#if UNITY_EDITOR\n[Category("X"), Test]\npublic void EditorOnly() {}\n#else\nint a = 1;\n#endif\n'))
        self.assertTrue(editor_if_block_problems("#if UNITY_EDITOR\n[TestCaseAttribute(1)]\npublic void EditorOnly(int v) {}\n#else\nint a = 1;\n#endif\n"))
        self.assertTrue(editor_if_block_problems("#if UNITY_EDITOR\n[\n    Test\n]\npublic void EditorOnly() {}\n#else\nint a = 1;\n#endif\n"))

    def test_editor_only_runtime_names_ignores_braces_in_literals_and_comments(self):
        sample = self.root / "editor-only-scan"
        sample.mkdir()
        (sample / "Sample.cs").write_text(
            "#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER // editor and core\n"
            "internal sealed class Tap\n"
            "{\n"
            "    internal void Visible() { }\n"
            "    private struct Inner // {\n"
            "    {\n"
            "        internal void Parse(char next)\n"
            "        {\n"
            "            char open = '{';\n"
            "            char close = '}';\n"
            "            string text = $\"Expected ',' or '}}' in object, found '{next}'.\";\n"
            "        }\n"
            "        internal void HiddenAfterBraces() { }\n"
            "    }\n"
            "    internal void VisibleAfterInner() { }\n"
            "}\n"
            "#endif\n",
            encoding="utf-8",
        )
        names = editor_only_runtime_names(sample)
        self.assertEqual({"Tap", "Visible", "VisibleAfterInner"}, names)

    def test_archive_is_pristine_and_requires_compilation_receipt(self):
        status, log = self.run_validation("-ArchiveSmoke", archive=self.archive)
        self.assertEqual(status, 0, log)
        project = self.root / f"dxaudio-unity-{VERSION}-control"
        self.assertFalse((project / "DxAudio").exists())
        self.assert_documentation_assemblies(project, analysis=False, integration=False)
        manifest = json.loads((project / "Packages/manifest.json").read_text(encoding="utf-8-sig"))
        self.assertEqual(
            manifest,
            {"dependencies": {"com.unity.modules.audio": "1.0.0", "com.unity.modules.imgui": "1.0.0", "com.wallstop-studios.dxaudio": "file:dxaudio.tgz"}},
        )
        status, log = self.run_validation("-ArchiveSmoke", archive=self.archive, control="missing-receipt")
        self.assertNotEqual(status, 0, log)
        self.assertIn("did not emit the expected player script validation receipt", log)
        status, log = self.run_validation("-ArchiveSmoke", archive=self.archive, control="missing-editor-docs")
        self.assertNotEqual(status, 0, log)
        self.assertIn("Unity did not compile the documentation examples", log)
        status, log = self.run_validation("-ArchiveSmoke")
        self.assertNotEqual(status, 0, log)
        self.assertIn("pristine consumer tarball is missing", log)

    def test_integration_player_smoke_has_a_distinct_manifest_and_receipt(self):
        status, log = self.run_validation("-IntegrationPlayerSmoke", archive=self.archive, integration="3.3.0")
        self.assertEqual(status, 0, log)
        project = self.root / f"dxaudio-unity-{VERSION}-control"
        self.assert_documentation_assemblies(project, analysis=False, integration=True)
        manifest = json.loads((project / "Packages/manifest.json").read_text(encoding="utf-8-sig"))
        self.assertEqual(manifest["dependencies"]["com.wallstop-studios.dxmessaging"], "3.3.0")
        self.assertNotIn("com.unity.test-framework", manifest["dependencies"])
        self.assertNotIn("testables", manifest)
        for flags, version, control, expected in (
            (("-IntegrationPlayerSmoke",), "", "", "requires a DxMessaging version"),
            (("-ArchiveSmoke",), "3.3.0", "", "archive smoke requires the optional integration"),
            (("-IntegrationPlayerSmoke",), "3.3.0", "wrong-player-receipt", "did not emit the expected player script validation receipt"),
        ):
            with self.subTest(flags=flags, version=version, control=control):
                status, log = self.run_validation(*flags, archive=self.archive, integration=version, control=control)
                self.assertNotEqual(status, 0, log)
                self.assertIn(expected, log)

    def test_successful_editmode_reports_slowest_fixtures_and_cases(self):
        status, log = self.run_validation()
        self.assertEqual(status, 0, log)
        self.assertIn("4.100s  AnalyzerFixtures", log)
        self.assertLess(log.index("2.850s"), log.index("1.150s"))
        self.assertLess(log.index("1.150s"), log.index("0.100s"))
        summary = self.root / "summary.md"
        status, log = self.run_validation(control="slow-fixture", summary=summary)
        self.assertEqual(status, 0, log)
        self.assertIn("::warning::Fixture AnalyzerFixtures took 120.100s", log)
        self.assertIn("### Unity EditMode timings", summary.read_text(encoding="utf-8"))

    def test_editmode_reports_scoped_measurements(self):
        summary = self.root / "summary.md"
        status, log = self.run_validation(control="render-timing", summary=summary)
        self.assertEqual(status, 0, log)
        summary_text = summary.read_text(encoding="utf-8")
        for measurement in (
            "DxAudio DSP render: Noise Gate, added p95 534.00 us, wall-time reference 426.67 us (over).",
            "Mix Monitor Play probe over 100000 single-voice plays. Off 230.000 ms. On 299.000 ms.",
            "DxAudio Distortion timing: fixed controls, p50 340.00 us.",
        ):
            self.assertIn(measurement, log)
            self.assertIn(measurement, summary_text)
        self.assertIn("DxAudio Distortion samples: 0,0/15/45,1/25/75,3/350/1050,2/340/1020", log)
        self.assertNotIn("DxAudio Distortion samples:", summary_text)

    def test_timeout_kills_the_editor_and_descendant(self):
        child = self.root / "late-child.py"
        child.write_text(
            "import os, time\nfrom pathlib import Path\nimport _fake_lifetime\n"
            'lifetime = _fake_lifetime.hold(Path(os.environ["LATE_LOCK"]))\n'
            'Path(__file__).with_suffix(".ready").touch()\n'
            "time.sleep(5)\n"
            "Path(os.environ[\"LATE_RECEIPT\"]).write_text(\"alive\", encoding=\"utf-8\")\n",
            encoding="utf-8",
        )
        status, log = self.run_validation("-EditorTimeoutSeconds", "4", control="timeout")
        self.assertNotEqual(status, 0, log)
        self.assertIn("Started descendant", log)
        self.assertIn("did not exit within 4 seconds", log)
        calls = self.editor_calls()
        self.assertEqual(1, len([call for call in calls if call["project"]]), log)
        self.assert_editors_stopped(calls, log)
        self.assertTrue(child.with_suffix(".ready").exists(), "the descendant did not start")
        time.sleep(3)
        self.assertFalse(_fake_lifetime.is_alive(self.root / "late.lock"), "the timeout left the descendant running")
        self.assertFalse((self.root / "late-receipt").exists())

    def process_observation(self, version=VERSION):
        return json.loads((self.root / f"dxaudio-results-{version}-control" / "process-observation.json").read_text(encoding="utf-8"))

    def test_watchdog_completion_requires_a_passing_receipt_and_preserves_real_exit(self):
        for control, expected_status, origin, exit_code, expected in (
            ("completion-hang", 0, "completion-grace", 0, "required shutdown after its grace period"),
            ("completion-no-xml", 1, "completion-grace", 0, "Unity did not write an EditMode result file"),
            ("completion-failed", 1, "completion-grace", 2, "Unity failed with exit code 2"),
            ("completion-real-failure", 1, "process-exit", 9, "Unity failed with exit code 9"),
        ):
            with self.subTest(control=control):
                status, log = self.run_validation(
                    "-EditorTimeoutSeconds", "20", "-EditorStallSeconds", "4", "-CompletionGraceSeconds", "5", control=control
                )
                self.assertEqual(status, expected_status, log)
                self.assertIn(expected, log)
                observation = self.process_observation()
                self.assertEqual(observation["Origin"], origin)
                if origin == "process-exit":
                    self.assertEqual(observation["RawExitCode"], exit_code)
                else:
                    self.assertEqual(observation["CompletionExitCode"], exit_code)

    def test_stall_fails_and_periodic_activity_avoids_stall(self):
        status, log = self.run_validation("-EditorTimeoutSeconds", "18", "-EditorStallSeconds", "4", control="stall")
        self.assertNotEqual(status, 0, log)
        self.assertIn("produced no log output for 4 seconds", log)
        self.assertEqual(self.process_observation()["Origin"], "stall-timeout")
        status, log = self.run_validation("-EditorTimeoutSeconds", "18", "-EditorStallSeconds", "4", control="chatty")
        self.assertEqual(status, 0, log)
        self.assertEqual(self.process_observation()["Origin"], "process-exit")

    def test_retries_only_a_transient_activation_error_before_startup(self):
        status, log = self.run_validation("-ActivationRetryBudgetSeconds", "7", control="activation-once")
        self.assertEqual(status, 0, log)
        self.assertIn("seat limit before project startup", log)
        final_log = self.root / f"dxaudio-results-{VERSION}-control" / "editmode.log"
        self.assertNotIn("20111", final_log.read_text(encoding="utf-8"))
        for control in ("activation-expired", "activation-after-startup", "activation-other-code", "activation-test-failure"):
            with self.subTest(control=control):
                status, log = self.run_validation("-ActivationRetryBudgetSeconds", "7", control=control)
                self.assertNotEqual(status, 0, log)
                self.assertNotIn("Retrying within the activation budget", log)
        status, log = self.run_validation("-ActivationRetryBudgetSeconds", "5", control="activation-persistent")
        self.assertNotEqual(status, 0, log)
        self.assertIn("Retrying within the activation budget", log)
        self.assertIn("20111", final_log.read_text(encoding="utf-8"))

    def test_licensing_warnings_report_observations_without_altering_success(self):
        status, log = self.run_validation(control="licensing-observations")
        self.assertEqual(status, 0, log)
        self.assertEqual(log.count("::warning::Licensing"), 3)
        self.assertIn("3 match(es)", log)
        self.assertNotIn("synthetic-private-value", log)

    def test_stage_failure_cannot_reuse_a_previous_receipt(self):
        status, log = self.run_validation()
        self.assertEqual(status, 0, log)
        results = self.root / f"dxaudio-results-{VERSION}-control" / "editmode-results.xml"
        self.assertTrue(results.is_file())
        (self.fixture / ".net-tests" / "prepare_analyzers.py").write_text("raise SystemExit(1)\n", encoding="utf-8")
        status, log = self.run_validation()
        self.assertNotEqual(status, 0, log)
        self.assertFalse(results.exists())

    def test_redacts_duplicate_credentials_in_log_and_test_failure(self):
        log = self.root / "unity.log"
        xml = self.root / "results.xml"
        secrets = [
            "SC-0000-SYNTHETIC",
            "SYNTHETIC_access-token...",
            "ghp_fakefakefakefake12345678",
            "synthetic-password",
            "AKIA0000FAKE0000FAKE",
            "NONREAL123TOKEN",
            "FAKE-LICENSE-0000-0000",
            "FakeBase64Secret1234==",
        ]
        text = (
            f"before Access token: {secrets[1]} UNITY_PASSWORD={secrets[3]} after\n"
            f"{secrets[4]} Authorization: Bearer {secrets[5]}\n"
            f'<License id="{secrets[6]}">\n'
            f'-----BEGIN PRIVATE KEY-----\n{secrets[7]}\n-----END PRIVATE KEY-----\n'
        )
        log.write_text(secrets[0] + "\n" + text, encoding="utf-8")
        xml.write_text(
            '<test-run><test-case fullname="' + secrets[2] + '" result="Failed" duration="2.325"><failure><message><![CDATA[' + text
            + ']]></message></failure></test-case></test-run>',
            encoding="utf-8",
        )
        command = ROOT / "scripts" / "unity" / "unity_validation.py"
        output = subprocess.run(
            [
                sys.executable,
                str(command),
                "tail",
                "--log-path",
                str(log),
                "--results-path",
                str(xml),
            ],
            capture_output=True,
            text=True,
            timeout=10,
        )
        self.assertEqual(output.returncode, 0, output.stdout + output.stderr)
        for secret in secrets:
            self.assertNotIn(secret, output.stdout)
        self.assertIn("before Access token:", output.stdout)
        self.assertIn("after", output.stdout)
        self.assertIn("1 failed case(s)", output.stdout)
        self.assertIn("2.325s  [REDACTED]", output.stdout)


def isolated_case(name):
    # Signal handlers and patches are process-wide. Give each test its own interpreter.
    started = time.monotonic()
    try:
        child = subprocess.run(
            [sys.executable, __file__, "--case", name],
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            text=True,
            errors="replace",
            check=False,
        )
    except OSError as error:
        return False, f"FAIL {name}: {error}"
    # An early exit, even with code zero, cannot stand in for a completed assertion.
    receipt = child.stdout.rstrip().rpartition("\n")[2]
    if child.returncode or not (receipt == f"PASS {name}" or receipt.startswith(f"SKIP {name}: ")):
        return False, f"FAIL {name} (exit {child.returncode})\n{child.stdout}"
    return True, f"{receipt} ({time.monotonic() - started:.2f}s)"


def run_controls():
    suite = unittest.defaultTestLoader.loadTestsFromModule(sys.modules[__name__])
    names = [test.id().removeprefix("__main__.") for group in suite for test in group]
    if not names or len(names) != suite.countTestCases():
        raise RuntimeError("The runner could not enumerate every Unity control.")
    started = time.monotonic()
    # Overlap the fake editors' real waits. Each case may itself launch three editors.
    with ThreadPoolExecutor(max_workers=4) as pool:
        results = list(pool.map(isolated_case, names))
    for _, report in results:
        print(report)
    failed = sum(not passed for passed, _ in results)
    print(f"Ran {len(results)} tests in {time.monotonic() - started:.3f}s, {failed} failed.")
    return int(failed != 0)


class AnalyzerDownloadTests(unittest.TestCase):
    """The pinned analyzers come from two CDNs, and a short outage of one must not fail a job."""

    def download(self, *answers, sources=("https://example.invalid/analyzer.dll",)):
        """Return the payload, or the error that ends the download, with the number of requests and the pauses."""
        replies = [answer if isinstance(answer, Exception) else contextlib.nullcontext(answer) for answer in answers]
        with (
            mock.patch("urllib.request.urlopen", side_effect=replies) as requests,
            mock.patch("time.sleep") as sleep,
            contextlib.redirect_stderr(io.StringIO()),
        ):
            try:
                result = prepare_analyzers.download(*sources)
            except (OSError, http.client.HTTPException) as error:
                result = error
        return result, requests.call_count, [call.args[0] for call in sleep.call_args_list]

    @staticmethod
    def status(code):
        return urllib.error.HTTPError("https://example.invalid/analyzer.dll", code, "status", {}, io.BytesIO())

    def test_a_short_outage_is_retried(self):
        cut = mock.Mock()
        cut.read.side_effect = http.client.IncompleteRead(b"analy")
        for failure in (self.status(503), self.status(429), urllib.error.URLError("refused"), TimeoutError(), cut):
            with self.subTest(failure=failure):
                self.assertEqual(self.download(failure, io.BytesIO(b"analyzer")), (b"analyzer", 2, [5.0]))

    def test_a_long_outage_fails_after_three_requests(self):
        last = self.status(502)
        self.assertEqual(self.download(self.status(503), self.status(503), last), (last, 3, [5.0, 15.0]))

    def test_a_wrong_address_fails_at_once(self):
        for code in (403, 404):
            with self.subTest(code=code):
                missing = self.status(code)
                self.assertEqual(self.download(missing), (missing, 1, []))

    def test_an_outage_of_one_source_uses_the_other_at_once(self):
        two = ("https://example.invalid/analyzer.dll", "https://example.test/analyzer.dll")
        payload = io.BytesIO(b"analyzer")
        self.assertEqual(self.download(self.status(503), payload, sources=two), (b"analyzer", 2, []))

        # The second source can refuse a busy address, and that must not end the wait for the first.
        payload = io.BytesIO(b"analyzer")
        self.assertEqual(self.download(self.status(503), self.status(403), payload, sources=two), (b"analyzer", 3, [5.0]))

        missing = self.status(404)
        self.assertEqual(self.download(self.status(404), missing, sources=two), (missing, 2, []))

    def test_the_analyzer_has_two_hosts(self):
        self.assertEqual(len({url.split("/")[2] for url in prepare_analyzers.WUH_SOURCES}), 2)


class ControlWorkerTests(unittest.TestCase):
    def test_only_success_with_a_matching_receipt_counts(self):
        for code, output, expected in (
            (0, "PASS case", True),
            (0, "SKIP case: Windows", True),
            (1, "PASS case", False),
            (0, "PASS case2", False),
            (0, "", False),
            (2, "assertion failed", False),
        ):
            with self.subTest(code=code, output=output):
                child = subprocess.CompletedProcess([], code, output)
                with mock.patch.object(subprocess, "run", return_value=child):
                    passed, report = isolated_case("case")
                self.assertEqual(passed, expected)
                self.assertIn("case", report)
                self.assertIn(output, report)


if __name__ == "__main__":
    if len(sys.argv) == 1:
        sys.exit(run_controls())
    if sys.argv[1] == "--case":
        name = sys.argv[2]
        result = unittest.main(argv=[__file__, "-q", name], exit=False).result
        if result.testsRun != 1 or not result.wasSuccessful():
            sys.exit(1)
        print(f"SKIP {name}: {result.skipped[0][1]}" if result.skipped else f"PASS {name}")
    else:
        unittest.main()
