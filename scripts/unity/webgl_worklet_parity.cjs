/*
    Replays the random graphs and live changes of `.net-tests/WorkletReference` in the shipped audio worklet, and compares each
    sample with the one that .NET gave, bit by bit. Usage: node webgl_worklet_parity.cjs <reference folder> [worklet folder]
*/
"use strict";

const fs = require("node:fs");
const path = require("node:path");
const { loadWorklet, WORKLET_FOLDER } = require("./webgl_worklet_scope.cjs");

/** Returns a text that names the first difference, or null. */
function compare(worklet, reference, samples) {
    const voice = worklet.open(reference);
    if (voice.last().state !== "ready") {
        return `did not open: ${voice.last().message}`;
    }
    const expected = new Uint32Array(samples.buffer, samples.byteOffset, samples.byteLength / 4);
    const { channels, blockFrames } = reference;
    const steps = new Map(reference.steps.map((step) => [step.quantum, step]));
    let problem = null;
    for (let quantum = 0; quantum < reference.quanta && !problem; ++quantum) {
        const step = steps.get(quantum);
        if (step) {
            voice.send(...step.calls);
            const report = voice.last();
            if (report.state !== "position" || report.frame !== step.frame || report.isActive !== step.isActive) {
                problem = `block ${quantum}: expected frame ${step.frame} and isActive ${step.isActive}, got ${JSON.stringify(report)}`;
            }
        }
        const [{ output }] = worklet.render([voice], { frames: blockFrames });
        output.forEach((buffer, channel) => {
            const bits = new Uint32Array(buffer.buffer);
            bits.forEach((value, frame) => {
                if (!problem && value !== expected[(quantum * blockFrames + frame) * channels + channel]) {
                    problem = `block ${quantum}, frame ${frame}, channel ${channel} differs`;
                }
            });
        });
    }
    voice.send(["close"]);
    return problem;
}

function main([folder, workletFolder = WORKLET_FOLDER]) {
    const names = fs.readdirSync(folder).filter((name) => name.endsWith(".json"));
    const worklet = loadWorklet({ folder: workletFolder });
    let failures = 0;
    for (const name of names) {
        const reference = JSON.parse(fs.readFileSync(path.join(folder, name), "utf8"));
        const samples = new Uint8Array(fs.readFileSync(path.join(folder, name.replace(/json$/, "f32"))));
        const problem = compare(worklet, reference, samples);
        if (problem) {
            ++failures;
            console.error(`${name}: ${problem}`);
        }
    }
    console.log(`${names.length - failures} of ${names.length} graphs match .NET bit for bit.`);
    return names.length === 0 || 0 < failures ? 1 : 0;
}

if (require.main === module) {
    process.exitCode = main(process.argv.slice(2));
}

module.exports = { compare };
