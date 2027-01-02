// The Web Audio bridge with the real worklet: the shipped script and module, stepped block by block without a browser.
"use strict";

const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");
const zlib = require("node:zlib");
const { loadWorklet, WORKLET_FOLDER } = require("../unity/webgl_worklet_scope.cjs");

const SAMPLE_RATE = 48000;
const BLOCK_SECONDS = 128 / SAMPLE_RATE;
const READY = 2;
const FAILED = 3;
const LOADING = 1;
const bridgeSource = fs.readFileSync(path.join(WORKLET_FOLDER, "../Plugins/WebGL/DxAudioWebBridge.jslib"), "utf8");
const moduleBytes = fs.readFileSync(path.join(WORKLET_FOLDER, "dxaudio-worklet.wasm.bytes"));
const TONE = {
    format: "dxaudio-graph",
    version: 1,
    name: "Tone",
    inputNode: "",
    outputNode: "out",
    nodes: [
        { name: "tone", type: "source.oscillator", properties: { waveform: "Sine", frequencyHz: 440, gain: 0.5 } },
        { name: "out", type: "junction" },
    ],
    edges: [{ from: "tone", to: "out" }],
};
// Lets each promise that is ready run, and the ones that they start.
const settle = () => new Promise((resolve) => setTimeout(resolve, 5));

/** A page with the bridge. Messages between its threads wait until `deliver` or `step`, as in a browser. */
function openPage({ packs = true, status = 200, change, hasWorklet = true, contextRate = SAMPLE_RATE, state = "running", folder = "files/" } = {}) {
    const worklet = loadWorklet({ change });
    const log = { warnings: [], fetched: [], modules: [] };
    const mail = [];
    const listeners = {};
    const voices = [];
    const clock = { milliseconds: 1000 };
    const document = { hidden: false, addEventListener: (name, listener) => (listeners[name] ||= []).push(listener) };

    class FakeNode {
        connect(target) {
            return target;
        }
        disconnect() {
            this.isConnected = false;
        }
    }
    class FakeParam {
        setValueAtTime() {}
        linearRampToValueAtTime() {}
        cancelScheduledValues() {}
    }
    class FakeContext {
        constructor() {
            this.sampleRate = contextRate;
            this.currentTime = 0.0;
            this.state = state;
            this.destination = new FakeNode();
            this.listeners = [];
            if (hasWorklet) {
                this.audioWorklet = { addModule: (url) => (log.modules.push(url), Promise.resolve()) };
            }
            log.context = this;
        }
        addEventListener(name, listener) {
            this.listeners.push(listener);
        }
        change(next) {
            this.state = next;
            this.listeners.forEach((listener) => listener());
        }
        resume() {
            return Promise.resolve();
        }
        createGain() {
            return Object.assign(new FakeNode(), { gain: new FakeParam() });
        }
        createChannelSplitter() {
            return new FakeNode();
        }
        createChannelMerger() {
            return new FakeNode();
        }
    }
    class FakeWorkletNode extends FakeNode {
        constructor(context, name, options) {
            super();
            assert.equal(name, "dxaudio-voice");
            this.isConnected = true;
            const { processorOptions } = options;
            const voice = worklet.open({ ...processorOptions, document: new TextDecoder().decode(processorOptions.document) });
            const node = this;
            this.messages = [];
            this.port = {
                onmessage: null,
                postMessage(data) {
                    node.messages.push(data);
                    mail.push({ time: worklet.scope.currentTime, send: () => voice.processor.port.onmessage({ data }) });
                },
            };
            const answer = (data) => mail.push({ time: worklet.scope.currentTime, send: () => node.port.onmessage && node.port.onmessage({ data }) });
            voice.reports.forEach(answer);
            voice.processor.port.postMessage = answer;
            voice.node = this;
            voices.push(voice);
        }
    }

    const heap = new Uint8Array(1 << 16);
    const library = {};
    const sandbox = {
        document,
        console: { warn: (text) => log.warnings.push(text) },
        AudioContext: FakeContext,
        AudioWorkletNode: FakeWorkletNode,
        addEventListener() {},
        Date: { now: () => clock.milliseconds },
        HEAPU8: heap,
        HEAPF32: new Float32Array(heap.buffer),
        UTF8ToString: (text) => text,
        WebAssembly,
        Response,
        Blob,
        DecompressionStream,
        fetch(url) {
            log.fetched.push(url);
            const body = packs ? zlib.gzipSync(moduleBytes) : moduleBytes;
            return Promise.resolve({
                ok: status === 200,
                status,
                url,
                arrayBuffer: () => Promise.resolve(body.buffer.slice(body.byteOffset, body.byteOffset + body.length)),
            });
        },
        LibraryManager: { library },
        autoAddDeps() {},
        mergeInto: Object.assign,
    };
    sandbox.window = sandbox;
    vm.runInNewContext(`${bridgeSource}\nvar DxAudioWebBridge = LibraryManager.library.$DxAudioWebBridge;`, sandbox);
    library.DxAudioWebSetWorkletFolder(folder, "?build=7");

    const write = (text, offset) => {
        const bytes = new TextEncoder().encode(text);
        heap.set(bytes, offset);
        return bytes.length;
    };
    const page = {
        library,
        log,
        voices,
        clock,
        context: () => log.context,
        setMemory: (memory) => (sandbox.HEAPU8 = memory),
        create: () => library.DxAudioWebCreateStream(SAMPLE_RATE, 2, 0.1),
        open(document_ = TONE) {
            const handle = page.create();
            return { handle, isOpen: library.DxAudioWebOpenGraph(handle, 0, write(JSON.stringify(document_), 0), 7, 0, 2 ** 53, 64) === 1 };
        },
        addParameter(handle, node, key) {
            library.DxAudioWebAddGraphParameter(handle, 0, write(node, 0), 64, write(key, 64));
        },
        // Each message keeps its place in the line, and waits for `lateBlocks` blocks of the sound.
        deliver(lateBlocks = 0) {
            const due = worklet.scope.currentTime - lateBlocks * BLOCK_SECONDS + 1e-9;
            while (mail.length > 0 && (lateBlocks === 0 || mail[0].time <= due)) {
                mail.shift().send();
            }
        },
        async step(blocks = 1, options = {}) {
            const heard = [];
            for (let block = 0; block < blocks; ++block) {
                await null;
                page.deliver(options.lateBlocks);
                worklet
                    .render(
                        voices.filter((voice) => voice.node.isConnected),
                        options,
                    )
                    .forEach(({ output }) => heard.push(...output[0]));
                log.context.currentTime = worklet.scope.currentTime;
                clock.milliseconds += BLOCK_SECONDS * 1000.0;
                page.deliver(options.lateBlocks);
            }
            return heard;
        },
        setHidden(hidden) {
            document.hidden = hidden;
            listeners.visibilitychange.forEach((listener) => listener());
        },
        state: (handle) => library.DxAudioWebGetGraphState(handle),
        frame: (handle) => library.DxAudioWebGetGraphFrame(handle),
        isActive: (handle) => library.DxAudioWebIsGraphActive(handle) === 1,
        gaps: (handle) => library.DxAudioWebGetUnderrunCount(handle),
        async ready(document_) {
            const voice = page.open(document_);
            assert(voice.isOpen);
            assert.equal(page.state(voice.handle), LOADING);
            for (let wait = 0; wait < 100 && page.state(voice.handle) === LOADING; ++wait) {
                await settle();
                page.deliver();
            }
            return voice.handle;
        },
    };
    return page;
}

const peak = (samples) => samples.reduce((most, sample) => Math.max(most, Math.abs(sample)), 0);
const loudestStep = (samples) => samples.reduce((most, sample, index) => (index < 2 ? 0 : Math.max(most, Math.abs(sample - 2 * samples[index - 1] + samples[index - 2]))), 0);

const tests = {
    async "loads the files once, also when a server unpacks them"() {
        for (const packs of [true, false]) {
            const page = openPage({ packs });
            const first = await page.ready();
            const second = await page.ready();
            assert.equal(page.state(first), READY);
            assert.equal(page.state(second), READY);
            assert.deepEqual(page.log.fetched, ["files/dxaudio-worklet.wasm.gz?build=7"]);
            assert.deepEqual(page.log.modules, ["files/dxaudio-worklet.js?build=7"]);
            assert.deepEqual(page.log.warnings, []);
        }
    },

    async "sends the changes of one frame as one message, also the ones from before it was ready"() {
        const page = openPage();
        const { handle } = page.open();
        page.addParameter(handle, "tone", "gain");
        page.library.DxAudioWebPostGraph(handle, 0, 0.25, -1);
        page.library.DxAudioWebStartGraph(handle);
        while (page.state(handle) === LOADING) {
            await settle();
            page.deliver();
        }
        const { messages } = page.voices[0].node;
        assert.deepEqual(
            messages.map((message) => Array.from(message.calls, (call) => call[0])),
            [["parameter", "post", "start"]],
        );
        const quiet = await page.step(20);
        assert(Math.abs(peak(quiet) - 0.25) < 0.001, `peak ${peak(quiet)}`);
        page.library.DxAudioWebPostGraph(handle, 0, 0.1, -1);
        page.library.DxAudioWebPostGraph(handle, 0, 0.5, -1);
        await null;
        assert.equal(messages.length, 2);
        assert(Math.abs(peak(await page.step(20)) - 0.5) < 0.001);
    },

    async "follows the graph between two reports"() {
        const page = openPage();
        const handle = await page.ready();
        await page.step(10);
        assert.equal(page.frame(handle), 0);
        page.library.DxAudioWebStartGraph(handle);
        await page.step(10);
        assert(Math.abs(page.frame(handle) - 1280) < 1e-6, `frame ${page.frame(handle)}`);
        page.library.DxAudioWebStopStream(handle);
        assert.equal(page.frame(handle), 0, "a stop rewinds at once");
        await page.step(10);
        assert.equal(page.frame(handle), 0);
        assert.equal(peak(await page.step(5)), 0);
        page.library.DxAudioWebStartGraph(handle);
        await page.step(3);
        assert(Math.abs(page.frame(handle) - 384) < 1e-6);
    },

    async "ignores a report from before the stop"() {
        const page = openPage();
        const handle = await page.ready();
        page.library.DxAudioWebStartGraph(handle);
        await page.step(10);
        const report = page.voices[0].node.port.onmessage;
        page.library.DxAudioWebStopStream(handle);
        report({ data: { state: "position", pass: 0, received: 1, frame: 9999, time: 0, isMoving: true, isActive: true, gaps: 3 } });
        assert.equal(page.frame(handle), 0);
        assert.equal(page.gaps(handle), 0);
    },

    async "counts as active until the audio thread has each start, and never for a level"() {
        const page = openPage();
        const handle = await page.ready();
        page.library.DxAudioWebStartGraph(handle);
        await page.step(2);
        const report = page.voices[0].node.port.onmessage;
        const idle = { state: "position", pass: 0, received: 1, frame: 256, time: 0, isMoving: true, isActive: false, gaps: 0 };
        report({ data: idle });
        assert.equal(page.isActive(handle), false);
        page.library.DxAudioWebPostGraph(handle, 0, 1, -1);
        await null;
        assert.equal(page.isActive(handle), false, "a level begins no source");
        page.library.DxAudioWebExpectGraphStart(handle, 4800);
        assert.equal(page.isActive(handle), true, "a start that waits for the message");
        await null;
        assert.equal(page.isActive(handle), true, "a message on its way");
        report({ data: { ...idle, received: 2 } });
        assert.equal(page.isActive(handle), true, "the answer to the level");
        report({ data: { ...idle, received: 3 } });
        assert.equal(page.isActive(handle), false);
        page.library.DxAudioWebExpectGraphStart(handle, 4800);
        page.library.DxAudioWebStopStream(handle);
        assert.equal(page.isActive(handle), false, "a stop ends what waits");
    },

    async "ends a note while a level changes in each frame and the messages are late"() {
        const note = {
            ...TONE,
            nodes: [{ name: "tone", type: "source.envelope", properties: { releaseSeconds: 0.02 } }, TONE.nodes[1]],
        };
        for (const lateBlocks of [1, 8, 16]) {
            const page = openPage();
            const handle = await page.ready(note);
            page.addParameter(handle, "tone", "gate");
            page.addParameter(handle, "tone", "sustainLevel");
            page.library.DxAudioWebBindGraph(handle, 0);
            page.library.DxAudioWebBindGraph(handle, 1);
            page.library.DxAudioWebStartGraph(handle);
            await page.step(20);
            assert.equal(page.isActive(handle), false);
            page.library.DxAudioWebPostGraph(handle, 0, 1, -1);
            page.library.DxAudioWebExpectGraphStart(handle, 0);
            const states = [];
            for (let frame = 0; frame < 200; ++frame) {
                if (frame === 50) {
                    page.library.DxAudioWebPostGraph(handle, 0, 0, -1);
                }
                page.library.DxAudioWebPostGraph(handle, 1, 0.5 + (frame % 2) * 0.1, -1);
                states.push(page.isActive(handle));
                await page.step(6, { lateBlocks });
            }
            assert(states.slice(0, 51).every(Boolean), `${lateBlocks} blocks late: active while the gate is open`);
            assert(!states.slice(120).some(Boolean), `${lateBlocks} blocks late: the note ended`);
        }
    },

    async "applies the changes of one frame in the order of their places"() {
        const filter = { type: "effect.filter", properties: { mode: "LowPass", frequencyHz: 8000 } };
        const tone = { name: "tone", type: "source.oscillator", properties: { waveform: "Sine", frequencyHz: 4000, gain: 0.5 } };
        const rack = { ...TONE, outputNode: "rack", nodes: [tone, { name: "rack", type: "chain", effects: [filter, filter] }], edges: [{ from: "tone", to: "rack" }] };
        for (const isBound of [true, false]) {
            const page = openPage();
            const handle = await page.ready(rack);
            page.addParameter(handle, "rack", "frequencyHz");
            page.addParameter(handle, "rack", "0.frequencyHz");
            if (isBound) {
                page.library.DxAudioWebBindGraph(handle, 0);
                page.library.DxAudioWebBindGraph(handle, 1);
            }
            page.library.DxAudioWebStartGraph(handle);
            page.library.DxAudioWebPostGraph(handle, 1, 60, -1);
            await page.step(20);
            page.library.DxAudioWebPostGraph(handle, 0, 8000, -1);
            page.library.DxAudioWebPostGraph(handle, 1, 60, -1);
            await page.step(200);
            const level = peak((await page.step(20)).slice(-1000));
            assert.equal(level < 0.01, isBound, `places ${isBound}: ${level}`);
        }
    },

    async "counts a scheduled start as active until its frame plays"() {
        const page = openPage();
        const handle = await page.ready({ ...TONE, nodes: [{ name: "tone", type: "source.envelope" }, TONE.nodes[1]] });
        assert.equal(page.isActive(handle), false);
        page.library.DxAudioWebStartGraph(handle);
        assert.equal(page.isActive(handle), true, "a start can begin a note of the graph");
        await page.step(4);
        assert.equal(page.isActive(handle), false);
        page.library.DxAudioWebExpectGraphStart(handle, 2000);
        await page.step(11);
        assert(page.frame(handle) < 2000);
        assert.equal(page.isActive(handle), true);
        await page.step(4);
        assert(page.frame(handle) > 2000);
        assert.equal(page.isActive(handle), false);
    },

    async "holds the graph of a hidden page and goes on without a click"() {
        const page = openPage();
        const handle = await page.ready();
        page.library.DxAudioWebStartGraph(handle);
        const before = await page.step(100);
        page.setHidden(true);
        const fade = await page.step(40);
        const held = page.frame(handle);
        assert(held > 100 * 128 + 0.05 * SAMPLE_RATE - 128 && held <= 100 * 128 + 0.05 * SAMPLE_RATE + 256, `held at ${held}`);
        const silent = await page.step(1000);
        assert.equal(peak(silent), 0);
        assert.equal(page.frame(handle), held);
        page.setHidden(false);
        const after = await page.step(100);
        assert(peak(after.slice(-2000)) > 0.49);
        const step = 20 * Math.log10(loudestStep([before, fade, silent, after].flat().slice(2)));
        assert(step < -50, `step ${step} dBFS`);
        assert.equal(page.gaps(handle), 0);
    },

    async "waits while the player has no focus, also when the page hides and shows in that time"() {
        const page = openPage();
        const { library } = page;
        const handle = await page.ready();
        library.DxAudioWebStartGraph(handle);
        await page.step(100);
        const changes = [
            [() => library.DxAudioWebSetFrozen(1), true],
            [() => page.setHidden(true), true],
            [() => page.setHidden(false), true],
            [() => library.DxAudioWebSetFrozen(0), false],
            [() => page.setHidden(true), true],
            [() => library.DxAudioWebSetFrozen(1), true],
            [() => library.DxAudioWebSetFrozen(0), true],
            [() => page.setHidden(false), false],
        ];
        for (const [index, [change, waits]] of changes.entries()) {
            change();
            await page.step(40);
            const from = page.frame(handle);
            const heard = peak(await page.step(100));
            assert.equal(heard === 0, waits, `change ${index}: peak ${heard}`);
            assert.equal(page.frame(handle) === from, waits, `change ${index}`);
        }
        assert.equal(page.gaps(handle), 0);
    },

    async "opens a voice that waits when the player has no focus"() {
        const page = openPage();
        const { library } = page;
        page.create();
        library.DxAudioWebSetFrozen(1);
        const handle = await page.ready();
        library.DxAudioWebStartGraph(handle);
        await page.step(40);
        assert.equal(peak(await page.step(40)), 0);
        library.DxAudioWebSetFrozen(0);
        assert(peak(await page.step(100)) > 0.49);
    },

    async "counts gaps of the sound and nothing else"() {
        const cases = [
            ["a late call that loses nothing", [3], 0],
            ["a gap of 15 ms", [15], 1],
            ["a gap of 120 ms", [120], 1],
            ["two gaps", [30, 0, 30], 2],
        ];
        for (const [name, losses, expected] of cases) {
            const page = openPage();
            const handle = await page.ready();
            page.library.DxAudioWebStartGraph(handle);
            await page.step(600);
            for (const lostMilliseconds of losses) {
                await page.step(1, { lostMilliseconds });
                await page.step(600);
            }
            assert.equal(page.gaps(handle), expected, name);
            page.library.DxAudioWebStopStream(handle);
            await page.step(2);
            assert.equal(page.gaps(handle), expected, `${name}, after a stop`);
            page.library.DxAudioWebStartGraph(handle);
            await page.step(600);
            await page.step(1, { lostMilliseconds: 30 });
            await page.step(600);
            assert.equal(page.gaps(handle), expected + 1, `${name}, and one after the next start`);
        }
    },

    async "counts a gap that the browser makes up for at once"() {
        const page = openPage();
        const handle = await page.ready();
        page.library.DxAudioWebStartGraph(handle);
        await page.step(600);
        await page.step(1, { lostMilliseconds: 120 });
        await page.step(1, { lostMilliseconds: -120 });
        await page.step(600);
        assert.equal(page.gaps(handle), 1);
    },

    async "renders each block of a longer output"() {
        const [expected, actual] = [128, 384].map((frames) => {
            const worklet = loadWorklet();
            const voice = worklet.open({ document: JSON.stringify(TONE) });
            voice.send(["start"]);
            return Array.from({ length: 3840 / frames }, () => Array.from(worklet.render([voice], { frames })[0].output[0])).flat();
        });
        assert(peak(expected) > 0.49);
        assert.deepEqual(actual, expected);
    },

    async "gives each side its own samples"() {
        const wide = {
            ...TONE,
            nodes: [
                { name: "tone", type: "source.noise", properties: { gain: 0.5 } },
                { name: "out", type: "chain", effects: [{ type: "effect.chorus", properties: { mix: 0.5 } }] },
            ],
        };
        const worklet = loadWorklet();
        const voice = worklet.open({ document: JSON.stringify(wide) });
        assert.equal(voice.last().state, "ready", voice.last().message);
        voice.send(["start"]);
        const [left, right] = Array.from({ length: 50 }, () => worklet.render([voice])[0].output).at(-1);
        assert(peak(left) > 0.01 && peak(right) > 0.01);
        assert.notDeepEqual(Array.from(left), Array.from(right));
    },

    async "plays on when the memory of the module moves"() {
        const play = (grows) => {
            const worklet = loadWorklet();
            const voice = worklet.open({ document: JSON.stringify(TONE) });
            voice.send(["start"]);
            const heard = Array.from({ length: 10 }, () => Array.from(worklet.render([voice])[0].output[0]));
            const size = voice.memoryBytes();
            for (let other = 0; grows && voice.memoryBytes() === size; ++other) {
                assert(other < 2000, "the memory never grew");
                worklet.open({ document: JSON.stringify(TONE) });
            }
            return [...heard, ...Array.from({ length: 10 }, () => Array.from(worklet.render([voice])[0].output[0]))].flat();
        };
        assert.deepEqual(play(true), play(false));
    },

    async "counts a graph that starts its own note as active from the start"() {
        const note = { ...TONE, nodes: [{ name: "tone", type: "source.envelope" }, TONE.nodes[1]], parameters: [{ nodePath: "tone", parameterKey: "gate", value: 1 }] };
        for (const document of [note, { ...note, parameters: [] }]) {
            const worklet = loadWorklet();
            const voice = worklet.open({ document: JSON.stringify(document) });
            assert.equal(voice.last().isActive, false);
            voice.send(["start"]);
            assert.equal(voice.last().isActive, true, "the first block decides");
            worklet.render([voice]);
            assert.equal(voice.last().isActive, document === note);
            voice.send(["start"]);
            voice.send(["stop", 1]);
            assert.equal(voice.last().isActive, false);
        }
    },

    "reads text from an address above 2 GB"() {
        const page = openPage();
        page.setMemory({ slice: (start, end) => [start, end] });
        for (const start of [16, 2 ** 31 - 4, 2 ** 31 + 16, 2 ** 32 - 8]) {
            assert.deepEqual([...page.library.$DxAudioWebBridge.bytesAt(start | 0, 8)], [start, start + 8]);
        }
    },

    async "tells when the last source ends"() {
        const drum = { ...TONE, nodes: [{ name: "tone", type: "source.kick-drum" }, TONE.nodes[1]] };
        const worklet = loadWorklet();
        const voice = worklet.open({ document: JSON.stringify(drum) });
        voice.send(["parameter", "tone", "trigger"], ["post", 0, 1, -1], ["start"]);
        assert.equal(voice.last().isActive, true);
        for (let block = 0; block < 3000 && voice.last().isActive; ++block) {
            worklet.render([voice]);
        }
        assert.equal(voice.last().isActive, false);
    },

    async "applies the calls of one message in their order"() {
        const worklet = loadWorklet();
        const voice = worklet.open({ document: JSON.stringify(TONE) });
        voice.send(["parameter", "tone", "gain"], ["post", 0, 0.1, -1], ["restore", 0, 0.4], ["start"]);
        const heard = Array.from({ length: 20 }, () => Array.from(worklet.render([voice])[0].output[0])).flat();
        assert(Math.abs(peak(heard) - 0.4) < 0.001, `peak ${peak(heard)}`);
    },

    async "applies a passed event again after a live change that came too late"() {
        for (const [since, level] of [
            [1000, 0.4],
            [1001, 0.1],
        ]) {
            const page = openPage();
            const handle = await page.ready();
            page.addParameter(handle, "tone", "gain");
            page.library.DxAudioWebScheduleGraph(handle, 0, 1000, 0.4);
            page.library.DxAudioWebStartGraph(handle);
            await page.step(20);
            page.library.DxAudioWebPostGraph(handle, 0, 0.1, since);
            await page.step(4);
            const heard = peak((await page.step(20)).slice(-1000));
            assert(Math.abs(heard - level) < 0.001, `from ${since}: peak ${heard}`);
        }
    },

    async "applies a live change again after the scheduled one before it"() {
        const page = openPage();
        const handle = await page.ready();
        page.addParameter(handle, "tone", "gain");
        page.library.DxAudioWebScheduleGraph(handle, 0, 6000, 0.4);
        page.library.DxAudioWebStartGraph(handle);
        await page.step(20);
        page.library.DxAudioWebPostGraph(handle, 0, 0.1, 12000);
        const levels = [];
        while (page.frame(handle) < 20000) {
            levels.push([page.frame(handle), peak(await page.step(8))]);
        }
        const at = (from, to) => levels.filter(([frame]) => from < frame && frame < to).map(([, level]) => level);
        const isNear = (expected) => (level) => Math.abs(level - expected) < 0.001;
        assert(at(3000, 4500).length > 0 && at(3000, 4500).every(isNear(0.1)), `before the event: ${at(3000, 4500)}`);
        assert(at(7500, 10500).length > 0 && at(7500, 10500).every(isNear(0.4)), `after the event: ${at(7500, 10500)}`);
        assert(at(13500, 20000).length > 0 && at(13500, 20000).every(isNear(0.1)), `after the change: ${at(13500, 20000)}`);
    },

    async "counts no gap while the browser starts or resumes its output"() {
        const page = openPage();
        const handle = await page.ready();
        page.library.DxAudioWebStartGraph(handle);
        await page.step(20);
        await page.step(1, { lostMilliseconds: 1000 });
        await page.step(600);
        assert.equal(page.gaps(handle), 0, "the start");
        page.context().change("suspended");
        page.context().change("running");
        await page.step(20);
        await page.step(1, { lostMilliseconds: 1000 });
        await page.step(600);
        assert.equal(page.gaps(handle), 0, "a resume");
        page.setHidden(true);
        await page.step(40);
        await page.step(40, { lostMilliseconds: 50 });
        page.setHidden(false);
        await page.step(600);
        assert.equal(page.gaps(handle), 0, "a hide");
    },

    async "falls back to the main thread when the files are missing"() {
        const page = openPage({ status: 404 });
        const handle = await page.ready();
        const second = page.open();
        assert.equal(page.state(handle), FAILED);
        assert.equal(second.isOpen, false, "a second voice does not try again");
        assert.equal(page.log.warnings.length, 1);
        assert.match(page.log.warnings[0], /404/);
        page.library.DxAudioWebPostGraph(handle, 0, 1, -1);
        page.library.DxAudioWebStopStream(handle);
        page.library.DxAudioWebDestroyStream(handle);
    },

    async "ends each voice when the module fails"() {
        const page = openPage({ change: (text) => text.replace("wasm.dx_render(", "if (this.seedOfDoom) throw new Error('planted'); wasm.dx_render(") });
        const first = await page.ready();
        const second = await page.ready();
        page.library.DxAudioWebStartGraph(first);
        page.library.DxAudioWebStartGraph(second);
        await page.step(5);
        page.voices[0].processor.seedOfDoom = true;
        await page.step(2);
        assert.equal(page.state(first), FAILED);
        assert.equal(page.state(second), FAILED);
        assert.equal(page.log.warnings.length, 1);
        assert.match(page.log.warnings[0], /planted/);
        assert(page.voices.every((voice) => !voice.node.isConnected));
    },

    async "names a node that the module does not know"() {
        const page = openPage();
        const handle = await page.ready({ ...TONE, nodes: [{ name: "tone", type: "source.none" }, TONE.nodes[1]] });
        assert.equal(page.state(handle), FAILED);
        assert.match(page.log.warnings[0], /source\.none/);
        assert.equal(page.library.$DxAudioWebBridge.workletProblem, "");
    },

    async "keeps the other voices when the module refuses one graph"() {
        const page = openPage();
        const before = await page.ready();
        const refused = await page.ready({ ...TONE, nodes: [{ name: "tone", type: "source.none" }, TONE.nodes[1]] });
        const after = await page.ready();
        assert.deepEqual([before, refused, after].map(page.state), [READY, FAILED, READY]);
        page.library.DxAudioWebStartGraph(before);
        page.library.DxAudioWebStartGraph(after);
        await page.step(200);
        assert.equal(page.frame(before) > 20000 && page.frame(after) > 20000, true);
        page.library.DxAudioWebDestroyStream(refused);
        assert.equal(page.log.warnings.length, 1);
    },

    async "waits for a slow server only while the sound runs"() {
        const page = openPage({ state: "suspended" });
        page.log.context = null;
        const { handle } = page.open();
        for (let wait = 0; wait < 100; ++wait) {
            page.clock.milliseconds += 250;
            assert.equal(page.state(handle), LOADING);
        }
        page.context().change("running");
        for (let wait = 0; wait < 39; ++wait) {
            page.clock.milliseconds += 250;
            assert.equal(page.state(handle), LOADING);
        }
        for (let wait = 0; wait < 4; ++wait) {
            page.clock.milliseconds += 250;
            page.state(handle);
        }
        assert.equal(page.state(handle), FAILED);
    },

    async "leaves a page that cannot have a worklet to the main thread"() {
        for (const [name, options] of Object.entries({
            "no https": { hasWorklet: false },
            "another rate": { contextRate: 44100 },
            "no files": { folder: "" },
        })) {
            const page = openPage(options);
            assert.equal(page.open().isOpen, false, name);
            assert.deepEqual(page.log.warnings, [], name);
            assert.deepEqual(page.log.fetched, [], name);
        }
    },

    async "frees the graph of each voice"() {
        const page = openPage();
        const sizes = [];
        for (let round = 0; round < 300; ++round) {
            const handle = await page.ready();
            page.library.DxAudioWebStartGraph(handle);
            await page.step(1);
            page.library.DxAudioWebDestroyStream(handle);
            await page.step(1);
            assert.equal(page.voices[round].processor.isClosed, true);
            if (round === 99 || round === 299) {
                sizes.push(page.voices[round].memoryBytes());
            }
        }
        assert.equal(sizes[1], sizes[0], "the memory grows with each voice");
    },
};

(async () => {
    const only = process.argv[2] || "";
    const chosen = Object.entries(tests).filter(([name]) => name.includes(only));
    assert(chosen.length > 0, `No test has a name with "${only}".`);
    for (const [name, test] of chosen) {
        try {
            await test();
        } catch (error) {
            console.error(`FAILED: ${name}`);
            throw error;
        }
    }
    console.log(`${chosen.length} worklet tests passed.`);
})().catch((error) => {
    console.error(error);
    process.exitCode = 1;
});
