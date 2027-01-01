/*
    Renders the Web Audio bridge (DxAudioWebBridge.jslib) in the browser's own engine, sample by sample.

    The drive loads this file into an empty page after the player's report. An OfflineAudioContext renders what a
    listener would hear, stops at each game frame, and lets the bridge act there, so no device or slow frame changes the
    result. Do not judge a click from a model of Web Audio instead: one passed a hide that clicked at -9.6 dBFS (#538).

    `window.__renderBridge(source)` resolves to one entry for each case, with the loudest step after each event. The
    step is the second difference, which for the 440 Hz tone alone is under -48 dBFS.
*/
window.__renderBridge = async function (source) {
    "use strict";
    var amplitude = 0.5;
    var leadSeconds = 0.1;
    var chunkFrames = 512;
    // Each pair of close events changes a level while the last change still runs.
    var schedule = [
        [0.5, "volume", 0.5],
        [0.7, "pan", 0.7],
        [0.9, "volume", 1.0],
        [1.1, "hide"],
        [1.5, "show"],
        [1.9, "hide"],
        [1.92, "show"],
        [1.94, "hide"],
        [2.3, "show"],
        [2.7, "volume", 0.2],
        [2.71, "volume", 0.9],
        [2.9, "volume", 0.3],
        [2.9, "volume", 1.0],
    ];
    var seconds = 3.3;
    var readTime = Object.getOwnPropertyDescriptor(BaseAudioContext.prototype, "currentTime").get;

    async function renderCase(name, sampleRate, channels, lagSeconds) {
        var heap = new Float32Array(chunkFrames * channels);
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
            "HEAPF32",
            "document",
            source + "\nvar DxAudioWebBridge = DxAudioWebBridgeLibrary.$DxAudioWebBridge;\nreturn DxAudioWebBridgeLibrary;",
        )({ library: {} }, ignore, ignore, heap, page);
        var bridge = library.$DxAudioWebBridge;
        var context = new OfflineAudioContext(2, Math.round(seconds * sampleRate), sampleRate);
        var resume = context.resume.bind(context);
        // The page's clock can be behind the audio thread, so a change that starts at once starts too late.
        Object.defineProperty(context, "state", { get: () => "running" });
        Object.defineProperty(context, "currentTime", { get: () => Math.max(0.0, readTime.call(context) - lagSeconds) });
        bridge.context = context;
        bridge.installVisibilityHandler();
        var handle = library.DxAudioWebCreateStream(sampleRate, channels, leadSeconds);
        var cursor = 0;
        var nextEvent = 0;
        var marks = [];

        // The rules of DspLiveVoice and LiveAudioPump.
        function pump() {
            if (library.DxAudioWebIsHidden(handle) || (library.DxAudioWebNeedsResume(handle) && !library.DxAudioWebBeginResume(handle))) {
                return;
            }
            var buffered = library.DxAudioWebGetBufferedSeconds(handle);
            while (buffered >= 0.0 && buffered < leadSeconds) {
                for (var frame = 0; frame < chunkFrames; ++frame) {
                    heap.fill(amplitude * Math.sin((2.0 * Math.PI * 440.0 * cursor++) / sampleRate), frame * channels, (frame + 1) * channels);
                }
                buffered = library.DxAudioWebPushInterleaved(handle, 0, chunkFrames, channels);
            }
        }

        function gameFrame() {
            var now = readTime.call(context);
            while (nextEvent < schedule.length && schedule[nextEvent][0] <= now) {
                var event = schedule[nextEvent++];
                marks.push({ name: event[1], time: now });
                if (event[1] === "volume") {
                    library.DxAudioWebSetVolume(handle, event[2]);
                } else if (event[1] === "pan") {
                    library.DxAudioWebSetPan(handle, event[2]);
                } else {
                    page.hidden = event[1] === "hide";
                    listeners.forEach((listener) => listener());
                }
            }
            pump();
        }

        function scheduleFrame(index) {
            var time = (Math.ceil(((index / 60.0) * sampleRate) / 128.0) * 128.0) / sampleRate;
            if (time < seconds - 0.02) {
                context.suspend(time).then(function () {
                    gameFrame();
                    scheduleFrame(index + 1);
                    resume();
                });
            }
        }

        gameFrame();
        scheduleFrame(1);
        var rendered = await context.startRendering();
        var output = [rendered.getChannelData(0), rendered.getChannelData(1)];

        function measure(from, to) {
            var first = Math.max(2, Math.round(from * sampleRate));
            var last = Math.min(rendered.length, Math.round(to * sampleRate));
            var step = 0.0;
            var energy = 0.0;
            output.forEach(function (samples) {
                for (var index = first; index < last; ++index) {
                    step = Math.max(step, Math.abs(samples[index] - 2.0 * samples[index - 1] + samples[index - 2]));
                    energy += samples[index] * samples[index];
                }
            });
            return { stepDbfs: 20.0 * Math.log10(Math.max(step, 1e-6)), rms: Math.sqrt(energy / Math.max(1, 2 * (last - first))) };
        }

        var end = seconds - leadSeconds;
        return {
            name: name,
            underruns: library.DxAudioWebGetUnderrunCount(handle),
            steadyDbfs: measure(0.1, marks[0].time).stepDbfs,
            playingRms: measure(end - 0.1, end).rms,
            events: marks.map(function (mark, index) {
                var next = index + 1 < marks.length ? marks[index + 1].time : end;
                // A short hide has no time to become silent, and the two changes in one frame share a window.
                var quiet = mark.name === "hide" && mark.time + 0.06 < next ? measure(mark.time + 0.055, next).rms : null;
                return { name: mark.name, time: mark.time, stepDbfs: measure(mark.time - 0.005, Math.max(next, mark.time + 0.005)).stepDbfs, hiddenRms: quiet };
            }),
        };
    }

    return [
        await renderCase("48 kHz mono", 48000, 1, 0.0),
        await renderCase("48 kHz mono, clock 8 ms late", 48000, 1, 0.008),
        await renderCase("44.1 kHz stereo, clock 5 ms late", 44100, 2, 0.005),
    ];
};
