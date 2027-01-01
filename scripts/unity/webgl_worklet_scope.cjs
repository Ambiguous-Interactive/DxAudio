/*
    Runs the shipped audio worklet of a WebGL player in Node: the processor script in a scope like the one of a browser's audio
    thread, with the real module. The checks step it block by block, so they need no browser and no clock.
*/
"use strict";

const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const WORKLET_FOLDER = path.join(__dirname, "../../Runtime/Platforms/WebGL/Worklet");

/** Loads the script and the module. `change` can edit the script, to plant a defect. */
function loadWorklet({ sampleRate = 48000, folder = WORKLET_FOLDER, change = (text) => text } = {}) {
    const scriptFile = path.join(folder, "dxaudio-worklet.js");
    const module = new WebAssembly.Module(fs.readFileSync(path.join(folder, "dxaudio-worklet.wasm.bytes")));
    let Voice = null;
    let memory = null;
    const scope = {
        sampleRate,
        currentTime: 0,
        currentFrame: 0,
        milliseconds: 1_000_000,
        // The script keeps its instance to itself, so take the memory as it starts.
        WebAssembly: {
            Module: WebAssembly.Module,
            Instance: function (...options) {
                const instance = new WebAssembly.Instance(...options);
                memory = instance.exports.memory;
                return instance;
            },
        },
        Date: { now: () => Math.floor(scope.milliseconds) },
        AudioWorkletProcessor: class {
            constructor() {
                const reports = [];
                this.port = { reports, onmessage: null, postMessage: (report) => reports.push(report) };
            }
        },
        registerProcessor: (_, type) => {
            Voice = type;
        },
    };
    vm.createContext(scope);
    vm.runInContext(change(fs.readFileSync(scriptFile, "utf8")), scope, { filename: scriptFile });

    const encode = (text) => new TextEncoder().encode(text);

    return {
        scope,
        /** Makes a voice as `new AudioWorkletNode` does. `send` gives it one message, and `reports` holds its answers. */
        open(settings) {
            const processorOptions = {
                module,
                channels: 2,
                blockFrames: 128,
                seedLow: 7,
                seedHigh: 0,
                totalFrames: 2 ** 53,
                parameterCapacity: 64,
                ...settings,
                document: encode(settings.document),
            };
            const processor = new Voice({ processorOptions });
            let number = 0;
            return {
                processor,
                channels: processorOptions.channels,
                reports: processor.port.reports,
                last: () => processor.port.reports[processor.port.reports.length - 1],
                memoryBytes: () => memory.buffer.byteLength,
                send: (...calls) => {
                    ++number;
                    const data = { number, calls: calls.map((call) => (call[0] === "parameter" ? [call[0], encode(call[1]), encode(call[2])] : call)) };
                    processor.port.onmessage({ data });
                },
            };
        },
        /** Renders one block of each voice. `lostMilliseconds` is time that passes with no sound, as in a dropout. */
        render(voices, { frames = 128, lostMilliseconds = 0 } = {}) {
            const blocks = voices.map((voice) => {
                const output = Array.from({ length: voice.channels }, () => new Float32Array(frames));
                return { output, isAlive: voice.processor.process([], [output], {}) };
            });
            scope.currentFrame += frames;
            scope.currentTime = scope.currentFrame / sampleRate;
            scope.milliseconds += (frames * 1000) / sampleRate + lostMilliseconds;
            return blocks;
        },
    };
}

module.exports = { loadWorklet, WORKLET_FOLDER };
