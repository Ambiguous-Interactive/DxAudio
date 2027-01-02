/*
    Plays a live graph in a real browser through the shipped bridge (DxAudioWebBridge.jslib) and worklet, and measures it.

    The page stands in for the C# side: `LiveGraphLink` sends the changes of a frame, and `WebLiveAudioSink` calls the bridge.
    A recorder node behind the bridge's last node keeps every sample of the audio thread, so the clicks, the silence of a hidden
    page and the delay of a change are those of the real output. A gap is time in which the sound's clock stood still.

    `window.__playWorklet(source, folder, options)` resolves to the measured values.
*/
window.__playWorklet = async function (source, folder, options) {
    "use strict";
    var settings = Object.assign({ seconds: 3.0, stallMilliseconds: 250.0, hideSeconds: 1.0, parameterChanges: 8, voices: 1 }, options);
    var sampleRate = 48000;
    var heap = new Uint8Array(1 << 20);
    var listeners = [];
    var page = {
        hidden: false,
        addEventListener: function (type, listener) {
            listeners.push(listener);
        },
    };
    var ignore = function () {};
    var library = new Function(
        "LibraryManager",
        "autoAddDeps",
        "mergeInto",
        "HEAPU8",
        "HEAPF32",
        "UTF8ToString",
        "document",
        source + "\nvar DxAudioWebBridge = DxAudioWebBridgeLibrary.$DxAudioWebBridge;\nreturn DxAudioWebBridgeLibrary;",
    )({ library: {} }, ignore, ignore, heap, new Float32Array(heap.buffer), (text) => text, page);
    var bridge = library.$DxAudioWebBridge;
    library.DxAudioWebSetWorkletFolder(folder, "");

    var frame = () => new Promise((resolve) => requestAnimationFrame(resolve));
    var pause = async function (milliseconds) {
        var end = performance.now() + milliseconds;
        while (performance.now() < end) {
            await frame();
        }
    };
    var write = function (text, offset) {
        var bytes = new TextEncoder().encode(text);
        heap.set(bytes, offset);
        return bytes.length;
    };

    // A sine of half the full level. Its own second difference is -55.6 dBFS, so a click stands out.
    var tone = {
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

    function openVoice() {
        var handle = library.DxAudioWebCreateStream(sampleRate, 2, 0.1);
        var length = write(JSON.stringify(settings.document || tone), 0);
        var isOpen = library.DxAudioWebOpenGraph(handle, 0, length, 7, 0, Math.pow(2, 53), 64) === 1;
        var nodeLength = write("tone", 0);
        var keyLength = write("gain", 16);
        library.DxAudioWebAddGraphParameter(handle, 0, nodeLength, 16, keyLength);
        return { handle: handle, isOpen: isOpen };
    }

    async function waitUntilReady(handle) {
        var started = performance.now();
        while (library.DxAudioWebGetGraphState(handle) === 1) {
            await frame();
        }
        return { state: library.DxAudioWebGetGraphState(handle), milliseconds: performance.now() - started };
    }

    var first = openVoice();
    var context = bridge.context;
    var ready = await waitUntilReady(first.handle);
    var result = { isOpen: first.isOpen, state: ready.state, loadMilliseconds: ready.milliseconds, problem: bridge.workletProblem };
    if (ready.state !== 2) {
        return result;
    }

    // Keeps the samples of the audio thread and hands them over in pieces.
    var recorderSource =
        "registerProcessor('recorder', class extends AudioWorkletProcessor { constructor() { super(); this.parts = []; this.start = -1;" +
        " this.port.onmessage = () => { this.port.postMessage({ start: this.start, parts: this.parts }); this.parts = []; this.start = -1; }; }" +
        " process(inputs) { if (inputs[0].length) { if (this.start < 0) this.start = currentFrame; this.parts.push(inputs[0][0].slice()); } return true; } });";
    await context.audioWorklet.addModule(URL.createObjectURL(new Blob([recorderSource], { type: "text/javascript" })));
    var recorder = new AudioWorkletNode(context, "recorder", { channelCount: 2, channelCountMode: "explicit", numberOfOutputs: 0 });
    var silence = context.createConstantSource();
    silence.offset.value = 0.0;
    silence.connect(recorder);
    silence.start();
    bridge.streams[first.handle].nodes[5].connect(recorder);

    function collect() {
        return new Promise(function (resolve) {
            recorder.port.onmessage = function (event) {
                var samples = new Float32Array(event.data.parts.reduce((sum, part) => sum + part.length, 0));
                var offset = 0;
                event.data.parts.forEach(function (part) {
                    samples.set(part, offset);
                    offset += part.length;
                });
                resolve({ start: event.data.start, samples: samples });
            };
            recorder.port.postMessage("collect");
        });
    }

    function loudestStep(record, from, to) {
        var step = 0.0;
        var last = Math.min(record.samples.length, Math.round(to * sampleRate) - record.start);
        for (var index = Math.max(2, Math.round(from * sampleRate) - record.start); index < last; ++index) {
            step = Math.max(step, Math.abs(record.samples[index] - 2.0 * record.samples[index - 1] + record.samples[index - 2]));
        }
        return 20.0 * Math.log10(Math.max(step, 1e-9));
    }

    function level(record, from, to) {
        var energy = 0.0;
        var begin = Math.max(0, Math.round(from * sampleRate) - record.start);
        var end = Math.min(record.samples.length, Math.round(to * sampleRate) - record.start);
        for (var index = begin; index < end; ++index) {
            energy += record.samples[index] * record.samples[index];
        }
        return Math.sqrt(energy / Math.max(1, end - begin));
    }

    function busy(milliseconds) {
        var end = performance.now() + milliseconds;
        while (performance.now() < end) {}
    }

    var gaps = () => library.DxAudioWebGetUnderrunCount(first.handle);
    var stats = context.playbackStats || context.playoutStats;
    var deviceGaps = () => (stats ? stats.underrunEvents || stats.fallbackFramesEvents || 0 : null);

    library.DxAudioWebStartGraph(first.handle);
    await pause(settings.seconds * 1000.0);
    result.gapsBeforeStall = gaps();
    result.deviceGapsBeforeStall = deviceGaps();
    await collect();

    // The stall. The sound must not notice it.
    var stallStart = context.currentTime;
    busy(settings.stallMilliseconds);
    await pause(1500.0);
    var stalled = await collect();
    result.gapsAfterStall = gaps();
    result.deviceGapsAfterStall = deviceGaps();
    result.stallStepDecibels = loudestStep(stalled, stallStart - 0.05, context.currentTime);
    result.stallLevel = level(stalled, stallStart, stallStart + settings.stallMilliseconds * 0.001);

    // Later voices start while the first one plays.
    var others = [];
    for (var index = 1; index < settings.voices; ++index) {
        others.push(openVoice());
    }
    for (var other of others) {
        await waitUntilReady(other.handle);
        library.DxAudioWebStartGraph(other.handle);
    }
    await pause(1200.0);
    result.otherVoices = others.length;
    result.otherVoicesPlaying = others.filter((voice) => library.DxAudioWebGetGraphFrame(voice.handle) > sampleRate * 0.5).length;
    result.gapsAfterOtherVoices = gaps();
    result.deviceGapsAfterOtherVoices = deviceGaps();
    others.forEach((voice) => library.DxAudioWebDestroyStream(voice.handle));

    // A change, from the frame that makes it to the sample that has it.
    result.changeMilliseconds = [];
    result.pumpMilliseconds = [];
    for (var change = 0; change < settings.parameterChanges; ++change) {
        await pause(60.0 + change * 7.0);
        await collect();
        await frame();
        var value = change % 2 === 0 ? 0.1 : 0.5;
        var changeTime = context.currentTime;
        var pumpStart = performance.now();
        library.DxAudioWebPostGraph(first.handle, 0, value, -1);
        result.pumpMilliseconds.push(performance.now() - pumpStart);
        await pause(150.0);
        var changed = await collect();
        var found = -1.0;
        var window_ = Math.round(sampleRate / 440.0);
        for (var at = Math.round(changeTime * sampleRate); at < changeTime * sampleRate + 0.14 * sampleRate; at += 16) {
            var peak = 0.0;
            for (var near = at; near < at + window_; ++near) {
                peak = Math.max(peak, Math.abs(changed.samples[near - changed.start] || 0.0));
            }
            if (Math.abs(peak - value) < 0.1) {
                found = at / sampleRate;
                break;
            }
        }
        result.changeMilliseconds.push(found < 0.0 ? null : (found - changeTime) * 1000.0);
    }
    library.DxAudioWebPostGraph(first.handle, 0, 0.5, -1);
    await pause(200.0);

    // Hide and show.
    await collect();
    var frameBefore = library.DxAudioWebGetGraphFrame(first.handle);
    var hideTime = context.currentTime;
    page.hidden = true;
    listeners.forEach((listener) => listener());
    await pause(settings.hideSeconds * 1000.0);
    var frameHidden = library.DxAudioWebGetGraphFrame(first.handle);
    var showTime = context.currentTime;
    page.hidden = false;
    listeners.forEach((listener) => listener());
    await pause(1200.0);
    var shown = await collect();
    result.hideStepDecibels = loudestStep(shown, hideTime, context.currentTime);
    result.hiddenLevel = level(shown, hideTime + 0.15, showTime);
    result.playedFramesAfterHide = frameHidden - frameBefore;
    result.shownLevel = level(shown, showTime + 0.2, showTime + 0.5);
    for (var sample = Math.round(showTime * sampleRate); sample < shown.start + shown.samples.length; ++sample) {
        if (0.001 < Math.abs(shown.samples[sample - shown.start])) {
            result.resumeMilliseconds = (sample / sampleRate - showTime) * 1000.0;
            break;
        }
    }
    result.gapsAfterShow = gaps();

    // A stop is silent, and a second start plays from the first frame.
    library.DxAudioWebStopStream(first.handle);
    await pause(200.0);
    result.frameAfterStop = library.DxAudioWebGetGraphFrame(first.handle);
    var stopTime = context.currentTime;
    await pause(100.0);
    library.DxAudioWebStartGraph(first.handle);
    await pause(300.0);
    var again = await collect();
    result.stoppedLevel = level(again, stopTime, stopTime + 0.05);
    result.restartedLevel = level(again, context.currentTime - 0.1, context.currentTime - 0.02);

    // The control: a busy audio thread must count as a gap, or the zeros above show nothing.
    var blockerSource =
        "registerProcessor('blocker', class extends AudioWorkletProcessor { process() { var end = Date.now() + 120; while (Date.now() < end) {} return false; } });";
    var gapsBeforeBlock = gaps();
    await context.audioWorklet.addModule(URL.createObjectURL(new Blob([blockerSource], { type: "text/javascript" })));
    new AudioWorkletNode(context, "blocker").connect(context.destination);
    await pause(2000.0);
    result.gapsOfBlockedThread = gaps() - gapsBeforeBlock;
    result.state = library.DxAudioWebGetGraphState(first.handle);
    result.problem = bridge.workletProblem;
    library.DxAudioWebDestroyStream(first.handle);
    return result;
};
