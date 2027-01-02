// Probe the browser hook and the Web Audio bridge hide/show lifecycle.
"use strict";

const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

class Source {
    constructor(buffer) {
        this.buffer = buffer;
        this.context = context;
    }
    start() {}
    stop() {}
}
const context = { currentTime: 12 };
globalThis.window = globalThis;
globalThis.AudioBufferSourceNode = Source;
globalThis.addEventListener = () => {};
require("../unity/webgl_shim.js");
const report = window.__audioReport;
assert.equal(report.ready, true);

function capture(phase, stopAt, change) {
    report.phase = phase;
    delete report.drums[phase];
    const data = new Float32Array(96000).fill(0.25);
    const buffer = { length: data.length, sampleRate: 48000, duration: 2, numberOfChannels: 1, getChannelData: () => data };
    const first = new Source(buffer);
    first.start(context.currentTime - (change === "finished" ? buffer.duration : 0), 0);
    if (stopAt !== null) first.stop(stopAt);
    if (change === "sample") data[data.length - 1] = 0.5;
    const second = new Source(change === "buffer" ? { ...buffer } : buffer);
    if (change === "context") second.context = { ...context };
    second.start(context.currentTime, 0);
    return report.drums[phase];
}

// Unity pauses the first baked source and restarts the very same buffer.
const resumed = capture("tight-baked", context.currentTime);
assert.equal(resumed.starts, 1);
assert.equal(resumed.resumes, 1);
assert.equal(atob(resumed.pcm).length, 96000 * 4);
assert.equal(capture("open-baked", 0).starts, 1);

// Each of these is an additional play or a different stream of samples.
assert.equal(capture("tight-baked", null).starts, 2);
assert.equal(capture("tight-baked", context.currentTime + 1).starts, 2);
assert.equal(capture("tight-baked", 0, "sample").starts, 2);
assert.equal(capture("tight-baked", 0, "buffer").starts, 2);
assert.equal(capture("tight-baked", 0, "context").starts, 2);
assert.equal(capture("tight-baked", 0, "finished").starts, 2);
assert.equal(capture("tight-bridge", 0).starts, 2);

// The Web Audio bridge with the shim, on a fake context. The fake AudioParam follows the specification: a ramp starts at the
// event before it, and cancelAndHoldAtTime adds an event only when a ramp runs. Firefox also rounds each time to a sample, so
// every check runs with and without that. The browsers' own output is measured in the drive.
const SAMPLE_RATE = 48000;
const CHUNK_FRAMES = 512;
const FADE_SECONDS = 0.05;
const AUDIO_THREAD_LEAD_SECONDS = 0.008;
let roundsTimes = false;
const bridgeSource = fs.readFileSync(path.resolve(__dirname, "../../Runtime/Platforms/WebGL/Plugins/WebGL/DxAudioWebBridge.jslib"), "utf8");
const shimSource = fs.readFileSync(path.resolve(__dirname, "../unity/webgl_shim.js"), "utf8");

class FakeAudioParam {
    constructor(value, rate) {
        this.onEventTime = (time) => (roundsTimes ? Math.round(time * rate) / rate : time);
        this.events = [{ time: 0.0, kind: "set", value }];
    }
    insert(eventTime, kind, value) {
        const time = this.onEventTime(eventTime);
        const next = this.events.findIndex((event) => event.time > time);
        this.events.splice(next < 0 ? this.events.length : next, 0, { time, kind, value });
    }
    setValueAtTime(value, time) {
        this.insert(time, "set", value);
    }
    linearRampToValueAtTime(value, time) {
        this.insert(time, "ramp", value);
    }
    cancelScheduledValues(cancelTime) {
        const time = this.onEventTime(cancelTime);
        this.events = this.events.filter((event) => event.time < time);
    }
    cancelAndHoldAtTime(time) {
        const held = this.valueAt(time);
        const next = this.events.find((event) => event.time > time);
        this.events = this.events.filter((event) => event.time <= time);
        if (next && next.kind === "ramp") {
            this.insert(time, "ramp", held);
        }
    }
    valueAt(time) {
        let from = this.events[0];
        for (const to of this.events.slice(1)) {
            if (to.time > time) {
                return to.kind === "ramp" ? from.value + ((to.value - from.value) * (time - from.time)) / (to.time - from.time) : from.value;
            }
            from = to;
        }
        return from.value;
    }
}

function openBridge({ needsGesture = false, contextRate = SAMPLE_RATE, streamRate = SAMPLE_RATE, leadSeconds = 0.1 } = {}) {
    const listeners = {};
    const listen = (name, listener) => (listeners[name] ||= []).push(listener);
    const dispatch = (name) => (listeners[name] || []).forEach((listener) => listener());
    const page = { hidden: false, addEventListener: listen };
    const clock = { milliseconds: 1000 };
    const nodes = { sources: [], gains: [] };
    let gestureSeen = !needsGesture;
    let created = null;
    let refusals = 0;

    class FakeAudioNode {
        connect(target) {
            return target;
        }
        disconnect() {}
    }
    class FakeSource extends FakeAudioNode {
        start(when) {
            this.startTime = when;
            this.endTime = when + this.buffer.duration;
            nodes.sources.push(this);
        }
        stop(when = this.context.currentTime) {
            this.endTime = Math.min(this.endTime, when);
        }
    }
    class FakeContext {
        constructor() {
            this.sampleRate = contextRate;
            this.currentTime = 0.0;
            this.state = gestureSeen ? "running" : "suspended";
            this.destination = new FakeAudioNode();
            created = this;
        }
        addEventListener() {}
        resume() {
            ++log.resumes;
            if (refusals > 0) {
                --refusals;
                return Promise.reject(new Error("refused"));
            }
            if (gestureSeen) {
                this.state = "running";
            }
            return Promise.resolve();
        }
        createGain() {
            const node = Object.assign(new FakeAudioNode(), { gain: new FakeAudioParam(1.0, contextRate) });
            nodes.gains.push(node.gain);
            return node;
        }
        createChannelSplitter() {
            return new FakeAudioNode();
        }
        createChannelMerger() {
            return new FakeAudioNode();
        }
        createBuffer(channels, length, sampleRate) {
            const data = Array.from({ length: channels }, () => new Float32Array(length));
            return { numberOfChannels: channels, length, sampleRate, duration: length / sampleRate, getChannelData: (index) => data[index] };
        }
        createBufferSource() {
            return Object.assign(new FakeSource(), { context: this });
        }
    }

    const library = {};
    const heap = new Float32Array(CHUNK_FRAMES).fill(0.5);
    const log = { resumes: 0, log() {}, info() {} };
    const sandbox = {
        navigator: { userAgent: "node-probe" },
        document: page,
        console: log,
        AudioNode: FakeAudioNode,
        BaseAudioContext: FakeContext,
        AudioContext: FakeContext,
        AudioBufferSourceNode: FakeSource,
        addEventListener: listen,
        Date: { now: () => clock.milliseconds },
        HEAPF32: heap,
        LibraryManager: { library },
        autoAddDeps() {},
        mergeInto: Object.assign,
    };
    sandbox.window = sandbox;
    vm.runInNewContext(shimSource, sandbox);
    vm.runInNewContext(`${bridgeSource}\nvar DxAudioWebBridge = LibraryManager.library.$DxAudioWebBridge;`, sandbox);
    const handle = library.DxAudioWebCreateStream(streamRate, 1, leadSeconds);
    assert(handle > 0);
    return {
        handle,
        library,
        nodes,
        context: created,
        report: sandbox.__audioReport,
        volume: nodes.gains[0],
        visibility: nodes.gains[1],
        sides: nodes.gains.slice(2, 4),
        mark: (event) => log.log(`dxaudio-web-smoke ${JSON.stringify(event)}`),
        push: () => library.DxAudioWebPushInterleaved(handle, 0, CHUNK_FRAMES, 1),
        // The rules of DspLiveVoice and LiveAudioPump.
        fill(change = false) {
            if (library.DxAudioWebIsPaused()) {
                return -1.0;
            }
            if (change) {
                assert(library.DxAudioWebFlushAfter(handle, 0.01) >= 0.0);
            }
            let buffered = library.DxAudioWebGetBufferedSeconds(handle);
            while (buffered >= 0.0 && buffered < 0.1) {
                buffered = this.push();
            }
            return buffered;
        },
        wait(seconds) {
            clock.milliseconds += seconds * 1000.0;
            if (created.state === "running") {
                created.currentTime += seconds;
            }
        },
        setHidden(hidden) {
            page.hidden = hidden;
            dispatch("visibilitychange");
        },
        refuse(count) {
            refusals = count;
        },
        resumes: () => log.resumes,
        gesture(name) {
            gestureSeen = true;
            dispatch(name);
        },
    };
}

// Runs a change, and fails when the level leaves the line that the audio thread already rendered past currentTime.
function assertNoJump(bridge, param, limit, change, label) {
    const now = bridge.context.currentTime + AUDIO_THREAD_LEAD_SECONDS;
    let last = param.valueAt(now);
    change();
    for (let frame = 0; frame < 0.2 * SAMPLE_RATE; ++frame) {
        const value = param.valueAt(now + frame / SAMPLE_RATE);
        assert(Math.abs(value - last) <= limit, `${label}: the level jumps from ${last} to ${value} after ${((frame / SAMPLE_RATE) * 1000).toFixed(2)} ms`);
        last = value;
    }
}

function assertNear(actual, expected, message) {
    assert(Math.abs(actual - expected) < 1e-9, `${message || "level"}: ${actual}, not ${expected}`);
}

const FADE_STEP = 1.05 / (0.04 * SAMPLE_RATE);
const LEVEL_STEP = 1.05 / (0.005 * SAMPLE_RATE);

function assertHides(bridge, label) {
    const now = bridge.context.currentTime;
    assertNoJump(bridge, bridge.visibility, FADE_STEP, () => bridge.setHidden(true), label);
    assert(Math.abs(bridge.visibility.valueAt(now + FADE_SECONDS)) < 1e-9, `${label}: not silent after the fade`);
    for (const source of bridge.nodes.sources) {
        assert(source.endTime <= now + FADE_SECONDS + 1e-9 || source.startTime >= source.endTime, `${label}: a source plays on`);
    }
    assert.equal(bridge.library.DxAudioWebIsPaused(), 1);
    assert.equal(bridge.push(), -1.0);
}

function assertShows(bridge, label) {
    const now = bridge.context.currentTime;
    const before = bridge.nodes.sources.length;
    bridge.setHidden(false);
    assert.equal(bridge.context.state, "running");
    assert.equal(bridge.library.DxAudioWebIsPaused(), 0);
    assert(bridge.fill() >= 0.1);
    const first = bridge.nodes.sources[before];
    assert(first.startTime - now <= 0.2, `${label}: resumes after ${first.startTime - now} s`);
    const frame = first.startTime * bridge.context.sampleRate;
    assert(Math.abs(frame - Math.round(frame)) < 1e-6, `${label}: starts between two samples`);
    assert(Math.abs(bridge.visibility.valueAt(first.startTime)) < 1e-9, `${label}: starts loud`);
    assertNear(bridge.visibility.valueAt(first.startTime + FADE_SECONDS), 1.0);
    return first;
}

function checkBridge() {
    // A hide of 30 s. A browser can also stop the clock of a hidden page.
    for (const clockStops of [false, true]) {
        const bridge = openBridge();
        bridge.mark({ event: "phase", name: "live" });
        bridge.fill();
        bridge.mark({ event: "phase", name: "live-visibility" });
        bridge.mark({ event: "visibility-ready", hideSeconds: 30, underrunsBefore: 0 });
        for (let cycle = 0; cycle < 2; ++cycle) {
            // The level's last event is then long ago, where a ramp without an event at its start would begin.
            for (let frame = 0; frame < 60; ++frame) {
                bridge.wait(1.0 / 60.0);
                bridge.fill();
            }
            assertHides(bridge, `hide ${cycle}`);
            if (clockStops) {
                bridge.context.state = "suspended";
            }
            bridge.wait(30.0);
            const first = assertShows(bridge, `show ${cycle}`);
            for (const source of bridge.nodes.sources.slice(0, bridge.nodes.sources.indexOf(first))) {
                assert(source.endTime <= bridge.context.currentTime + 1e-9, "a source from before the hide plays after it");
            }
        }
        bridge.mark({ event: "live-visibility", ok: true, underrunsAfter: 0 });
        bridge.mark({ event: "done", voices: 0, held: 0 });
        const visibility = bridge.report.visibility;
        assert.equal(visibility.ok, true);
        assert.equal(visibility.hideCount, 2);
        assert.equal(visibility.showCount, 2);
        assert.equal(visibility.pushedWhileHidden, 0);
        assert.equal(visibility.preHideAudioAfterShow, 0);
        assert(visibility.resumeLatencyMs >= 0 && visibility.resumeLatencyMs <= 200, `resume ${visibility.resumeLatencyMs}`);
        assert(visibility.postShowRms >= 0.3, `postShowRms ${visibility.postShowRms}`);
        assert.equal(visibility.underrunsDelta, 0);
        assert.equal(bridge.library.DxAudioWebGetUnderrunCount(bridge.handle), 0);
    }

    // A tab that hides, shows and hides again within one fade, on a context that did not take the stream's rate.
    for (const pushes of [false, true]) {
        // The first chunk starts 40% of this lead ahead, which is not a whole sample.
        const bridge = openBridge({ streamRate: 44100, leadSeconds: 0.037 });
        bridge.fill();
        bridge.wait(0.05);
        const end = bridge.context.currentTime + FADE_SECONDS;
        assertHides(bridge, "first hide");
        bridge.wait(0.01);
        assertNoJump(
            bridge,
            bridge.visibility,
            FADE_STEP,
            () => {
                bridge.setHidden(false);
                if (pushes) {
                    bridge.fill();
                }
            },
            "flicker show",
        );
        bridge.wait(0.01);
        assertNoJump(bridge, bridge.visibility, FADE_STEP, () => bridge.setHidden(true), "second hide");
        assert(Math.abs(bridge.visibility.valueAt(end)) < 1e-9);
        assert(Math.abs(bridge.visibility.valueAt(end + 1.0)) < 1e-9, "the canceled fade-in still runs");
        bridge.wait(1.0);
        assertShows(bridge, "flicker end");
    }

    // The second hide comes when the new queue is about to sound or already does, because the page's clock is late. It fades.
    {
        const bridge = openBridge();
        bridge.fill();
        bridge.wait(0.2);
        bridge.fill();
        bridge.setHidden(true);
        bridge.wait(0.02);
        bridge.setHidden(false);
        const before = bridge.nodes.sources.length;
        bridge.fill();
        bridge.wait(0.025);
        const first = bridge.nodes.sources[before];
        assert(first.startTime - bridge.context.currentTime < AUDIO_THREAD_LEAD_SECONDS, "the queue does not sound yet");
        assertNoJump(bridge, bridge.visibility, FADE_STEP, () => bridge.setHidden(true), "a hide of a new queue");
        assert(first.endTime - first.startTime > 0.01, "the hide cuts a queue that sounds");
    }

    // Volume and pan move without a jump while the stream plays, also when a change interrupts the last one.
    {
        const bridge = openBridge();
        const setVolume = (value) => () => assert.equal(bridge.library.DxAudioWebSetVolume(bridge.handle, value), 1);
        const setPan = (value) => () => assert.equal(bridge.library.DxAudioWebSetPan(bridge.handle, value), 1);
        const at = (level) => level.valueAt(bridge.context.currentTime);
        setVolume(0.5)();
        bridge.fill();
        assertNear(bridge.volume.valueAt(bridge.nodes.sources[0].startTime), 0.5, "a new queue starts at its level");
        for (const [pan, left, right] of [
            [0.7, 0.3, 1.0],
            [-0.1, 1.0, 0.9],
        ]) {
            for (let frame = 0; frame < 60; ++frame) {
                bridge.wait(1.0 / 60.0);
                bridge.fill();
            }
            assertNoJump(bridge, bridge.volume, LEVEL_STEP, setVolume(1.0), "volume");
            bridge.wait(0.012);
            assertNoJump(bridge, bridge.volume, LEVEL_STEP, setVolume(0.2), "volume during a ramp");
            assertNoJump(bridge, bridge.volume, LEVEL_STEP, setVolume(0.9), "volume twice in one frame");
            // One call moves both sides, so the change of the first check is the one that the second check also hears.
            assertNoJump(bridge, bridge.sides[1], LEVEL_STEP, () => assertNoJump(bridge, bridge.sides[0], LEVEL_STEP, setPan(pan), "left"), "right");
            bridge.wait(0.02);
            assert(Math.abs(at(bridge.volume) - 0.9) < 1e-9);
            assert(Math.abs(at(bridge.sides[0]) - left) < 1e-6 && Math.abs(at(bridge.sides[1]) - right) < 1e-6, `pan ${pan} is not the native balance`);
        }

        // A ramp can end after the last source of a hide, where Chrome skips it. The next queue sets the level again.
        bridge.setHidden(true);
        bridge.wait(0.045);
        setVolume(0.2)();
        bridge.wait(1.0);
        bridge.volume.events = [{ time: 0.0, kind: "set", value: 0.9 }];
        assertShows(bridge, "volume after a hide");
        assertNear(at(bridge.volume), 0.2);
    }

    // A change in each frame replaces the queue before its first chunk plays. The voice must play anyway, without a gap.
    for (const frameRate of [30, 60, 144]) {
        const bridge = openBridge();
        const play = (frames) => {
            const before = bridge.nodes.sources.length;
            let played = null;
            for (let frame = 0; frame < frames; ++frame) {
                bridge.fill(true);
                bridge.wait(1.0 / frameRate);
                for (const source of bridge.nodes.sources.slice(before).filter((item) => item.startTime < item.endTime && item.startTime <= bridge.context.currentTime)) {
                    if (played !== null && source.startTime > played.startTime) {
                        assert(Math.abs(source.startTime - played.endTime) < 1e-9, `${frameRate} fps: a gap at ${source.startTime}`);
                    }
                    played = played === null || source.startTime > played.startTime ? source : played;
                }
            }
            assert(played !== null && played.endTime >= bridge.context.currentTime, `${frameRate} fps: a change in each frame makes the voice silent`);
        };
        play(2 * frameRate);
        bridge.setHidden(true);
        bridge.wait(1.0);
        bridge.setHidden(false);
        play(frameRate);
        assert.equal(bridge.library.DxAudioWebGetUnderrunCount(bridge.handle), 0);

        // A long frame is an underrun, also when that frame changes a parameter.
        bridge.wait(0.5);
        bridge.fill(true);
        assert.equal(bridge.library.DxAudioWebGetUnderrunCount(bridge.handle), 1);
    }

    // A tab can hide before the first chunk of a queue starts. The chunk must not start in the fade.
    {
        const bridge = openBridge();
        bridge.fill();
        bridge.wait(0.005);
        bridge.setHidden(true);
        for (const source of bridge.nodes.sources) {
            assert(source.endTime <= source.startTime, "a chunk starts after the hide");
        }
        bridge.wait(0.3);
        assertShows(bridge, "a hide before the first chunk");
    }

    // The frame count goes on over a hide, so that a flush afterwards finds its place.
    {
        const bridge = openBridge();
        bridge.fill();
        const queued = bridge.nodes.sources.length * CHUNK_FRAMES;
        bridge.setHidden(true);
        bridge.wait(1.0);
        bridge.setHidden(false);
        assert.equal(bridge.library.DxAudioWebFlushAfter(bridge.handle, 0.01), queued);
    }

    // A phone call stops the clock, and the browser can refuse the first resume() after it.
    for (const [state, refusals] of [
        ["suspended", 2],
        ["interrupted", 2],
        ["suspended", Infinity],
    ]) {
        const bridge = openBridge();
        bridge.fill();
        bridge.setHidden(true);
        bridge.context.state = state;
        bridge.wait(1.0);
        bridge.refuse(refusals);
        bridge.setHidden(false);
        for (let frame = 0; frame < 60; ++frame) {
            bridge.fill();
            bridge.wait(1.0 / 60.0);
        }
        assert.equal(bridge.context.state, refusals === 2 ? "running" : state, `${state}: no second resume()`);
        assert(bridge.resumes() <= 6, `${state}: ${bridge.resumes()} calls`);
    }

    // An underrun inside a fade-in starts a new queue, and that sets each level again.
    {
        const bridge = openBridge({ leadSeconds: 0.04 });
        bridge.push();
        bridge.setHidden(true);
        bridge.wait(1.0);
        bridge.setHidden(false);
        bridge.push();
        bridge.wait(0.12);
        bridge.visibility.events = [{ time: 0.0, kind: "set", value: 0.6 }];
        const before = bridge.nodes.sources.length;
        bridge.push();
        assert.equal(bridge.library.DxAudioWebGetUnderrunCount(bridge.handle), 1);
        assertNear(bridge.visibility.valueAt(bridge.nodes.sources[before].startTime), 1.0);
    }

    // Only a voice that sounded fades in. The first sound of an idle voice keeps its attack.
    for (const stops of [false, true]) {
        const bridge = openBridge();
        if (stops) {
            bridge.fill();
        }
        bridge.setHidden(true);
        bridge.wait(0.3);
        if (stops) {
            bridge.library.DxAudioWebStopStream(bridge.handle);
        }
        bridge.setHidden(false);
        const before = bridge.nodes.sources.length;
        bridge.fill();
        assertNear(bridge.visibility.valueAt(bridge.nodes.sources[before].startTime), 1.0);
    }

    // A browser refuses audio before the first gesture, and forgets a resume() from before it. The graph waits for it.
    for (const gesture of ["pointerdown", "pointerup", "mousedown", "touchend", "keydown"]) {
        const bridge = openBridge({ needsGesture: true });
        for (let frame = 0; frame < 60; ++frame) {
            assert.equal(bridge.fill(), -1.0);
            bridge.wait(1.0 / 60.0);
        }
        assert.equal(bridge.context.state, "suspended");
        assert(bridge.resumes() <= 2, "a resume() for each frame before the gesture, which Chrome writes to the console");
        // The browser can refuse the gesture's own resume() too.
        bridge.refuse(gesture === "keydown" ? 1 : 0);
        bridge.gesture(gesture);
        if (gesture === "keydown") {
            bridge.wait(0.3);
            assert.equal(bridge.fill(), -1.0);
        }
        assert.equal(bridge.context.state, "running", `${gesture} does not start the stream`);
        assert(bridge.fill() >= 0.1);
        assert.equal(bridge.library.DxAudioWebGetUnderrunCount(bridge.handle), 0);
    }
}

for (const rounds of [false, true]) {
    roundsTimes = rounds;
    checkBridge();
}
