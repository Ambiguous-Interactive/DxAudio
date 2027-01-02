/*
    Renders the Web Audio bridge (DxAudioWebBridge.jslib) in the browser's own engine, sample by sample.

    The drive loads this file into an empty page after the player's report. An OfflineAudioContext renders what a
    listener would hear, stops at each game frame, and lets the bridge act there, so no device or slow frame changes the
    result. Do not judge a click from a model of Web Audio instead: one passed a hide that clicked at -9.6 dBFS (#538).

    Firefox cannot suspend an OfflineAudioContext. There a small worklet holds the audio thread at each game frame, which needs
    a page with shared memory (the headers Cross-Origin-Opener-Policy and Cross-Origin-Embedder-Policy).

    `window.__renderBridge(source)` resolves to one entry for each case, with the loudest step after each event and the
    quietest 50 ms of the time that must sound. The step is the second difference, which for the 440 Hz tone alone is
    under -48 dBFS.
*/
window.__renderBridge = async function (source) {
    "use strict";
    var amplitude = 0.5;
    var leadSeconds = 0.1;
    var chunkFrames = 512;
    // Each pair of close events changes a level while the last change still runs.
    var usualEvents = [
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
    var firstSound = 0.03;
    var usualSounding = [
        [0.1, 1.1],
        [1.65, 1.9],
        [2.45, 3.2],
    ];
    // The second hide comes when the new queue sounds already, but the page's clock says that the first fade still runs. That
    // takes four of Firefox's batches, which fit between the game frames at 0.6507 s and 0.6933 s.
    var shortShow = {
        events: [
            [0.65, "hide"],
            [0.6501, "show"],
            [0.68, "hide"],
            [1.0, "show"],
        ],
        sounding: [
            [0.1, 0.65],
            [1.1, 3.2],
        ],
    };
    var seconds = 3.3;
    var readTime = Object.getOwnPropertyDescriptor(BaseAudioContext.prototype, "currentTime").get;
    var holderSource =
        "registerProcessor('holder', class extends AudioWorkletProcessor {" +
        " constructor(options) { super(); this.shared = options.processorOptions; }" +
        " process() { var shared = this.shared; if (shared[1] <= currentFrame) { shared[2] = currentFrame; Atomics.store(shared, 0, 1);" +
        " while (Atomics.load(shared, 0) === 1) {} } return true; } });";

    var canSuspend = typeof OfflineAudioContext.prototype.suspend === "function";
    var task = () => new Promise((resolve) => setTimeout(resolve, 0));

    // Starts a holder that stands still at the first frame from `shared[1]` on. Then `shared[0]` is 1 and `shared[2]` is the frame.
    async function addHolder(context) {
        var shared = new Int32Array(new SharedArrayBuffer(12));
        await context.audioWorklet.addModule(URL.createObjectURL(new Blob([holderSource], { type: "text/javascript" })));
        new AudioWorkletNode(context, "holder", { processorOptions: shared }).connect(context.destination);
        return shared;
    }

    async function waitForHolder(shared) {
        while (Atomics.load(shared, 0) === 0) {
            await task();
        }
    }

    async function releaseHolder(shared, nextFrame) {
        // The changes of a task reach the audio thread after it.
        await task();
        await task();
        shared[1] = nextFrame;
        Atomics.store(shared, 0, 0);
    }

    // Firefox renders offline in batches, and a change during one batch sounds from the next. Returns the frames of a batch.
    async function measureBatch(sampleRate) {
        if (canSuspend) {
            return 128;
        }
        var context = new OfflineAudioContext(1, 8192, sampleRate);
        var source = context.createConstantSource();
        var shared = await addHolder(context);
        source.offset.value = 0.25;
        source.connect(context.destination);
        source.start();
        var rendering = context.startRendering();
        await waitForHolder(shared);
        source.offset.value = 0.5;
        await releaseHolder(shared, 0x7fffffff);
        var samples = (await rendering).getChannelData(0);
        return Math.max(128, samples.indexOf(0.5));
    }

    // Calls `act(time)` for each frame that `nextFrame(index)` names, just before the audio of that frame.
    async function pace(context, batch, nextFrame, act) {
        if (canSuspend) {
            var schedule = function (index) {
                var frame = nextFrame(index);
                if (frame !== null) {
                    context.suspend(frame / context.sampleRate).then(function () {
                        act(readTime.call(context));
                        schedule(index + 1);
                        OfflineAudioContext.prototype.resume.call(context);
                    });
                }
            };
            schedule(1);
            return context.startRendering();
        }

        var shared = await addHolder(context);
        shared[1] = nextFrame(1) - batch;
        var rendering = context.startRendering();
        for (var index = 1; nextFrame(index) !== null; ++index) {
            await waitForHolder(shared);
            act((shared[2] + batch) / context.sampleRate);
            var next = nextFrame(index + 1);
            await releaseHolder(shared, next === null ? 0x7fffffff : next - batch);
        }
        return rendering;
    }

    async function renderCase(name, sampleRate, channels, lagSeconds, changesEachFrame, firstHide, plan) {
        var events = plan ? plan.events : usualEvents;
        var sounding = plan ? plan.sounding : usualSounding;
        if (firstHide) {
            events = [
                [firstHide, "hide"],
                [0.2, "show"],
            ].concat(events);
        }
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
        var batch = await measureBatch(sampleRate);
        var heldTime = 0.0;
        // The page's clock can be behind the audio thread, so a change that starts at once starts too late.
        Object.defineProperty(context, "state", { get: () => "running" });
        Object.defineProperty(context, "currentTime", { get: () => Math.max(0.0, heldTime - lagSeconds) });
        bridge.context = context;
        bridge.installVisibilityHandler();
        var handle = library.DxAudioWebCreateStream(sampleRate, channels, leadSeconds);
        var cursor = 0;
        var nextEvent = 0;
        var marks = [];

        // The rules of DspLiveVoice and LiveAudioPump.
        function pump() {
            if (library.DxAudioWebIsPaused()) {
                return;
            }
            if (changesEachFrame) {
                // The tone depends only on its frame, so the output must not show where the old queue ends.
                cursor = library.DxAudioWebFlushAfter(handle, 0.01);
            }
            var buffered = library.DxAudioWebGetBufferedSeconds(handle);
            while (buffered >= 0.0 && buffered < leadSeconds) {
                for (var frame = 0; frame < chunkFrames; ++frame) {
                    heap.fill(amplitude * Math.sin((2.0 * Math.PI * 440.0 * cursor++) / sampleRate), frame * channels, (frame + 1) * channels);
                }
                buffered = library.DxAudioWebPushInterleaved(handle, 0, chunkFrames, channels);
            }
        }

        function gameFrame(now) {
            heldTime = now;
            while (nextEvent < events.length && events[nextEvent][0] <= now) {
                var event = events[nextEvent++];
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

        function nextFrame(index) {
            // The first game frame comes with the first hide, so that it lands on the same side of the first sample everywhere.
            var time = (firstHide || 1.0 / 60.0) + (index - 1) / 60.0;
            var frame = Math.ceil((time * sampleRate) / batch) * batch;
            return frame < (seconds - 0.02) * sampleRate ? frame : null;
        }

        gameFrame(0.0);
        var rendered = await pace(context, batch, nextFrame, gameFrame);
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
        var quietest = Infinity;
        sounding.forEach(function (span) {
            for (var from = firstHide ? Math.max(span[0], 0.35) : span[0]; from + 0.05 <= span[1]; from += 0.05) {
                quietest = Math.min(quietest, measure(from, from + 0.05).rms);
            }
        });
        return {
            name: name,
            underruns: library.DxAudioWebGetUnderrunCount(handle),
            playingRms: quietest,
            events: marks.map(function (mark, index) {
                var next = index + 1 < marks.length ? marks[index + 1].time : end;
                // A short hide has no time to become silent, and the two changes in one frame share a window.
                var fade = mark.time < firstSound ? 0.0 : 0.055;
                var quiet = mark.name === "hide" && mark.time + 0.06 < next ? measure(mark.time + fade, next).rms : null;
                return { name: mark.name, time: mark.time, stepDbfs: measure(mark.time, Math.max(next, mark.time + 0.005)).stepDbfs, hiddenRms: quiet };
            }),
        };
    }

    return [
        await renderCase("48 kHz mono", 48000, 1, 0.0, false),
        await renderCase("48 kHz mono, a hide before the first sample", 48000, 1, 0.0, false, 0.01),
        // The page's clock says that the first chunk did not start, but it already sounds, so a cut would click.
        await renderCase("44.1 kHz mono, a hide at the first sample, clock 8 ms late", 44100, 1, 0.008, false, firstSound),
        await renderCase("48 kHz mono, clock 8 ms late", 48000, 1, 0.008, false),
        await renderCase("44.1 kHz stereo, clock 5 ms late", 44100, 2, 0.005, false),
        await renderCase("48 kHz stereo, a change in each frame", 48000, 2, 0.0, true),
        await renderCase("44.1 kHz mono, a change in each frame, clock 5 ms late", 44100, 1, 0.005, true),
        await renderCase("48 kHz mono, a show within a fade, clock 9.5 ms late", 48000, 1, 0.0095, false, null, shortShow),
    ];
};
