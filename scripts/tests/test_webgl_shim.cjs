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

// End-to-end probe of DxAudioWebBridge.jslib + webgl_shim.js on a 30 s hide/show cycle,
// including a suspended AudioContext where currentTime freezes while hidden.
function runBridgeVisibilityProbe(suspendWhileHidden) {
    const bridgePath = path.resolve(__dirname, "../../Runtime/Platforms/WebGL/Plugins/WebGL/DxAudioWebBridge.jslib");
    const shimPath = path.resolve(__dirname, "../unity/webgl_shim.js");
    const bridgeSource = fs.readFileSync(bridgePath, "utf8");
    const shimSource = fs.readFileSync(shimPath, "utf8");

    const docListeners = {};
    const doc = {
        hidden: false,
        visibilityState: "visible",
        addEventListener(name, fn) {
            (docListeners[name] ||= []).push(fn);
        },
        dispatch(name) {
            for (const fn of docListeners[name] || []) fn();
        },
    };

    class FakeAudioParam {
        constructor(v) {
            this.value = v;
        }
        setValueAtTime(v) {
            this.value = v;
        }
        linearRampToValueAtTime(v) {
            this.value = v;
        }
        cancelScheduledValues() {}
        cancelAndHoldAtTime() {}
    }

    class FakeAudioNode {
        constructor(ctx) {
            this.context = ctx;
        }
        connect(dest) {
            return dest;
        }
        disconnect() {}
    }

    class FakeGainNode extends FakeAudioNode {
        constructor(ctx) {
            super(ctx);
            this.gain = new FakeAudioParam(1.0);
        }
    }

    class FakePannerNode extends FakeAudioNode {
        constructor(ctx) {
            super(ctx);
            this.pan = new FakeAudioParam(0.0);
        }
    }

    class FakeBufferSourceNode extends FakeAudioNode {
        constructor(ctx) {
            super(ctx);
            this.buffer = null;
            this.onended = null;
        }
        start() {}
        stop() {}
    }

    class FakeBaseAudioContext {
        constructor(opts) {
            this.sampleRate = (opts && opts.sampleRate) || 48000;
            this.currentTime = 0.0;
            this.state = "running";
            this.destination = new FakeAudioNode(this);
        }
        resume() {
            this.state = "running";
            return Promise.resolve();
        }
        createGain() {
            return new FakeGainNode(this);
        }
        createStereoPanner() {
            return new FakePannerNode(this);
        }
        createBuffer(ch, len, sr) {
            const data = Array.from({ length: ch }, () => new Float32Array(len));
            return {
                numberOfChannels: ch,
                length: len,
                sampleRate: sr,
                duration: len / sr,
                getChannelData(c) {
                    return data[c];
                },
            };
        }
        createBufferSource() {
            return new FakeBufferSourceNode(this);
        }
    }

    let createdCtx = null;
    class FakeAudioContext extends FakeBaseAudioContext {
        constructor(opts) {
            super(opts);
            createdCtx = this;
        }
    }

    let fakeNowMs = 1000;
    const FakeDate = { now: () => fakeNowMs };
    const lib = {};
    const HEAPF32 = new Float32Array(4096);
    const consoleStub = { log() {}, info() {} };
    const sandbox = {
        navigator: { userAgent: "node-probe" },
        document: doc,
        console: consoleStub,
        AudioParam: FakeAudioParam,
        AudioNode: FakeAudioNode,
        BaseAudioContext: FakeBaseAudioContext,
        AudioContext: FakeAudioContext,
        AudioBufferSourceNode: FakeBufferSourceNode,
        addEventListener() {},
        Float32Array,
        Uint8Array,
        DataView,
        Math,
        Date: FakeDate,
        HEAPF32,
        LibraryManager: { library: lib },
        autoAddDeps() {},
        mergeInto(dst, srcObj) {
            Object.assign(dst, srcObj);
        },
    };
    sandbox.window = sandbox;

    vm.runInNewContext(shimSource, sandbox);
    vm.runInNewContext(bridgeSource + "\nvar DxAudioWebBridge = LibraryManager.library.$DxAudioWebBridge;", sandbox);

    const sr = 48000;
    const handle = lib.DxAudioWebCreateStream(sr, 1, 0.1);
    assert(handle > 0);
    consoleStub.log('dxaudio-web-smoke {"event":"phase","name":"live"}');
    consoleStub.log('dxaudio-web-smoke {"event":"phase","name":"live-visibility"}');
    consoleStub.log('dxaudio-web-smoke {"event":"visibility-ready","hideSeconds":30,"underrunsBefore":0}');

    let frameCursor = 0;
    function pushSineChunk() {
        for (let i = 0; i < 512; ++i) {
            HEAPF32[i] = 0.5 * Math.sin((2 * Math.PI * 440 * frameCursor++) / sr);
        }
        return lib.DxAudioWebPushInterleaved(handle, 0, 512, 1);
    }

    for (let c = 0; c < 10; ++c) {
        assert(pushSineChunk() > 0);
    }

    // Hide the tab at t = 0.050 s.
    createdCtx.currentTime = 0.050;
    doc.hidden = true;
    doc.visibilityState = "hidden";
    doc.dispatch("visibilitychange");
    assert.equal(lib.DxAudioWebIsHidden(handle), 1);
    assert.equal(lib.DxAudioWebNeedsResume(handle), 1);
    assert.equal(pushSineChunk(), -1.0);

    if (suspendWhileHidden) {
        createdCtx.state = "suspended";
    } else {
        createdCtx.currentTime = 30.050;
    }
    fakeNowMs += 30000;

    // Show the tab 30 s later.
    doc.hidden = false;
    doc.visibilityState = "visible";
    doc.dispatch("visibilitychange");
    assert.equal(lib.DxAudioWebIsHidden(handle), 0);
    assert.equal(lib.DxAudioWebNeedsResume(handle), 1);
    assert.equal(lib.DxAudioWebBeginResume(handle), 1);
    assert.equal(lib.DxAudioWebNeedsResume(handle), 0);
    assert.equal(createdCtx.state, "running");

    for (let c = 0; c < 10; ++c) {
        assert(pushSineChunk() > 0);
    }

    consoleStub.log('dxaudio-web-smoke {"event":"live-visibility","ok":true,"underrunsAfter":0}');
    consoleStub.log('dxaudio-web-smoke {"event":"done","voices":0,"held":0}');

    const vis = sandbox.window.__audioReport.visibility;
    assert.equal(vis.ok, true);
    assert.equal(vis.hideCount, 1);
    assert.equal(vis.showCount, 1);
    assert.equal(vis.pushedWhileHidden, 0);
    assert.equal(vis.preHideAudioAfterShow, 0);
    assert(vis.preHideRms >= 0.3, `preHideRms ${vis.preHideRms}`);
    assert(vis.postHideRms <= 0.001, `postHideRms ${vis.postHideRms}`);
    assert(vis.resumeLatencyMs >= 0 && vis.resumeLatencyMs <= 200, `resume ${vis.resumeLatencyMs}`);
    assert(vis.postShowRms >= 0.3, `postShowRms ${vis.postShowRms}`);
    assert(vis.hideClickDbfs <= -40, `hideClickDbfs ${vis.hideClickDbfs}`);
    assert(vis.showClickDbfs <= -40, `showClickDbfs ${vis.showClickDbfs}`);
    assert.equal(vis.underrunsDelta, 0);
    assert.equal(lib.DxAudioWebGetUnderrunCount(handle), 0);
    lib.DxAudioWebDestroyStream(handle);
}

runBridgeVisibilityProbe(false);
runBridgeVisibilityProbe(true);

// Probe sub-50 ms tab flicker (hide -> show -> [optional push] -> hide) and mismatched buffer/context sample rates.
function runFlickerAndResampleProbe(pushBetweenFlicker) {
    const bridgePath = path.resolve(__dirname, "../../Runtime/Platforms/WebGL/Plugins/WebGL/DxAudioWebBridge.jslib");
    const shimPath = path.resolve(__dirname, "../unity/webgl_shim.js");
    const bridgeSource = fs.readFileSync(bridgePath, "utf8");
    const shimSource = fs.readFileSync(shimPath, "utf8");
    const docListeners = {};
    const doc = {
        hidden: false,
        visibilityState: "visible",
        addEventListener(name, fn) {
            (docListeners[name] ||= []).push(fn);
        },
        dispatch(name) {
            for (const fn of docListeners[name] || []) fn();
        },
    };
    class FakeAudioParam {
        constructor(v) {
            this.value = v;
        }
        setValueAtTime(v) {
            this.value = v;
        }
        linearRampToValueAtTime(v) {
            this.value = v;
        }
        cancelScheduledValues() {}
        cancelAndHoldAtTime() {}
    }
    class FakeAudioNode {
        constructor(ctx) {
            this.context = ctx;
        }
        connect(dest) {
            return dest;
        }
        disconnect() {}
    }
    class FakeGainNode extends FakeAudioNode {
        constructor(ctx) {
            super(ctx);
            this.gain = new FakeAudioParam(1.0);
        }
    }
    class FakeBufferSourceNode extends FakeAudioNode {
        constructor(ctx) {
            super(ctx);
            this.buffer = null;
            this.onended = null;
        }
        start() {}
        stop() {}
    }
    let createdCtx = null;
    class FakeBaseAudioContext {
        constructor() {
            // Simulate browser ignoring requested 44100 Hz and running at 48000 Hz.
            this.sampleRate = 48000;
            this.currentTime = 0.0;
            this.state = "running";
            this.destination = new FakeAudioNode(this);
        }
        resume() {
            this.state = "running";
            return Promise.resolve();
        }
        createGain() {
            return new FakeGainNode(this);
        }
        createBuffer(ch, len, sr) {
            const data = Array.from({ length: ch }, () => new Float32Array(len));
            return { numberOfChannels: ch, length: len, sampleRate: sr, duration: len / sr, getChannelData: (c) => data[c] };
        }
        createBufferSource() {
            return new FakeBufferSourceNode(this);
        }
    }
    class FakeAudioContext extends FakeBaseAudioContext {
        constructor() {
            super();
            createdCtx = this;
        }
    }
    let fakeNowMs = 1000;
    const lib = {};
    const HEAPF32 = new Float32Array(4096);
    const consoleStub = { log() {}, info() {} };
    const sandbox = {
        navigator: { userAgent: "node-probe" },
        document: doc,
        console: consoleStub,
        AudioParam: FakeAudioParam,
        AudioNode: FakeAudioNode,
        BaseAudioContext: FakeBaseAudioContext,
        AudioContext: FakeAudioContext,
        AudioBufferSourceNode: FakeBufferSourceNode,
        addEventListener() {},
        Float32Array,
        Uint8Array,
        DataView,
        Math,
        Date: { now: () => fakeNowMs },
        HEAPF32,
        LibraryManager: { library: lib },
        autoAddDeps() {},
        mergeInto(dst, srcObj) {
            Object.assign(dst, srcObj);
        },
    };
    sandbox.window = sandbox;
    vm.runInNewContext(shimSource, sandbox);
    vm.runInNewContext(bridgeSource + "\nvar DxAudioWebBridge = LibraryManager.library.$DxAudioWebBridge;", sandbox);

    const streamRate = 44100;
    const handle = lib.DxAudioWebCreateStream(streamRate, 1, 0.1);
    consoleStub.log('dxaudio-web-smoke {"event":"phase","name":"live-visibility"}');
    consoleStub.log('dxaudio-web-smoke {"event":"visibility-ready","hideSeconds":1,"underrunsBefore":0}');
    let cursor = 0;
    function push() {
        for (let i = 0; i < 512; ++i) HEAPF32[i] = 0.5 * Math.sin((2 * Math.PI * 440 * cursor++) / streamRate);
        return lib.DxAudioWebPushInterleaved(handle, 0, 512, 1);
    }
    for (let c = 0; c < 10; ++c) assert(push() > 0);

    // Hide #1 at 0.050
    createdCtx.currentTime = 0.050;
    doc.hidden = true;
    doc.dispatch("visibilitychange");
    // Flicker show #1 at 0.060 (10 ms later, mid-fade)
    createdCtx.currentTime = 0.060;
    fakeNowMs += 10;
    doc.hidden = false;
    doc.dispatch("visibilitychange");
    if (pushBetweenFlicker) {
        assert.equal(lib.DxAudioWebBeginResume(handle), 1);
        assert(push() > 0);
    }
    // Hide #2 at 0.070 (20 ms after hide #1, still mid-fade)
    createdCtx.currentTime = 0.070;
    fakeNowMs += 10;
    doc.hidden = true;
    doc.dispatch("visibilitychange");
    // Stay hidden 1 s, then show #2
    createdCtx.currentTime = 1.070;
    fakeNowMs += 1000;
    doc.hidden = false;
    doc.dispatch("visibilitychange");
    assert.equal(lib.DxAudioWebBeginResume(handle), 1);
    for (let c = 0; c < 10; ++c) assert(push() > 0);

    consoleStub.log('dxaudio-web-smoke {"event":"live-visibility","ok":true,"underrunsAfter":0}');
    consoleStub.log('dxaudio-web-smoke {"event":"done","voices":0,"held":0}');
    const vis = sandbox.window.__audioReport.visibility;
    assert(vis.hideClickDbfs <= -40, `flicker hideClickDbfs ${vis.hideClickDbfs}`);
    assert(vis.showClickDbfs <= -40, `flicker showClickDbfs ${vis.showClickDbfs}`);
    assert(vis.preHideRms >= 0.3, `flicker preHideRms ${vis.preHideRms}`);
    assert(vis.postHideRms <= 0.001, `flicker postHideRms ${vis.postHideRms}`);
    assert(vis.postShowRms >= 0.3, `flicker postShowRms ${vis.postShowRms}`);
    assert.equal(vis.preHideAudioAfterShow, 0);
    lib.DxAudioWebDestroyStream(handle);
}

runFlickerAndResampleProbe(false);
runFlickerAndResampleProbe(true);
