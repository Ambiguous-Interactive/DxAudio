// Probe the browser hook itself. The drive tests also check the saved report.
"use strict";

const assert = require("node:assert/strict");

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
