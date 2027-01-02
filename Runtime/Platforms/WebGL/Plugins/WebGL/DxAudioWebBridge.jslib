var DxAudioWebBridgeLibrary = {
    $DxAudioWebBridge: {
        context: null,
        nextHandle: 1,
        streams: {},
        visibilityInstalled: false,
        gestureInstalled: false,
        isHidden: false,
        isFrozen: false,
        allowsRetry: false,
        lastResumeMilliseconds: 0.0,
        visibilityFadeSeconds: 0.05,

        // The audio thread can be some milliseconds past currentTime, so a change starts after that.
        scheduleAheadSeconds: 0.01,

        // Where the worklet's files are. A build without them leaves this empty, and each voice renders on the main thread.
        workletFolder: "",
        workletQuery: "",
        worklet: null,
        workletProblem: "",
        workletLoadSeconds: 10.0,

        readHidden: function () {
            return typeof document !== "undefined" && Boolean(document.hidden);
        },

        // While the page is hidden or its clock stands still, each queued chunk would be lost or late.
        isPaused: function () {
            var ctx = DxAudioWebBridge.context;
            if (!ctx) {
                return true;
            }
            if (ctx.state === "running") {
                DxAudioWebBridge.allowsRetry = true;
                return DxAudioWebBridge.isHidden || DxAudioWebBridge.readHidden();
            }
            // A browser can refuse the resume() after an interruption. Before the first gesture it refuses each one.
            if (DxAudioWebBridge.allowsRetry && Date.now() - DxAudioWebBridge.lastResumeMilliseconds >= 250.0) {
                DxAudioWebBridge.resumeContext();
            }
            return true;
        },

        ensureContext: function (sampleRate) {
            if (DxAudioWebBridge.context && DxAudioWebBridge.context.state !== "closed") {
                DxAudioWebBridge.resumeContext();
                return DxAudioWebBridge.context;
            }
            var AudioCtx = window.AudioContext || window.webkitAudioContext;
            if (!AudioCtx) {
                return null;
            }
            var ctx = null;
            try {
                ctx = sampleRate > 0 ? new AudioCtx({ sampleRate: sampleRate }) : new AudioCtx();
            } catch (error) {
                try {
                    ctx = new AudioCtx();
                } catch (fallbackError) {
                    return null;
                }
            }
            DxAudioWebBridge.context = ctx;
            DxAudioWebBridge.worklet = null;
            ctx.addEventListener("statechange", DxAudioWebBridge.restartGraphClocks);
            DxAudioWebBridge.installVisibilityHandler();
            DxAudioWebBridge.installGestureHandler();
            DxAudioWebBridge.resumeContext();
            return ctx;
        },

        resumeContext: function () {
            var ctx = DxAudioWebBridge.context;
            if (!ctx || ctx.state === "running" || ctx.state === "closed" || DxAudioWebBridge.isHidden || DxAudioWebBridge.readHidden()) {
                return;
            }
            DxAudioWebBridge.lastResumeMilliseconds = Date.now();
            try {
                var resumed = ctx.resume();
                if (resumed && typeof resumed.catch === "function") {
                    resumed.catch(function () {});
                }
            } catch (error) {}
        },

        // A browser refuses audio until the first click, touch or key, and a resume() from before it does not count later.
        installGestureHandler: function () {
            if (DxAudioWebBridge.gestureInstalled || typeof window.addEventListener !== "function") {
                return;
            }
            DxAudioWebBridge.gestureInstalled = true;
            var onGesture = function () {
                DxAudioWebBridge.allowsRetry = true;
                DxAudioWebBridge.resumeContext();
            };
            var gestures = ["pointerdown", "pointerup", "mousedown", "touchend", "keydown"];
            for (var index = 0; index < gestures.length; ++index) {
                window.addEventListener(gestures[index], onGesture, true);
            }
        },

        installVisibilityHandler: function () {
            if (DxAudioWebBridge.visibilityInstalled || typeof document === "undefined" || !document.addEventListener) {
                return;
            }
            DxAudioWebBridge.visibilityInstalled = true;
            DxAudioWebBridge.isHidden = DxAudioWebBridge.readHidden();
            document.addEventListener("visibilitychange", function () {
                var hidden = DxAudioWebBridge.readHidden();
                DxAudioWebBridge.isHidden = hidden;
                var ctx = DxAudioWebBridge.context;
                if (!ctx || ctx.state === "closed") {
                    return;
                }
                var now = ctx.currentTime;
                var keys = Object.keys(DxAudioWebBridge.streams);
                DxAudioWebBridge.holdGraphs();
                if (hidden) {
                    for (var hideIndex = 0; hideIndex < keys.length; ++hideIndex) {
                        DxAudioWebBridge.hideStream(DxAudioWebBridge.streams[keys[hideIndex]], now);
                    }
                    return;
                }
                if (ctx.state !== "running") {
                    // The clock stopped inside a fade, and the rest of it would play now.
                    for (var showIndex = 0; showIndex < keys.length; ++showIndex) {
                        DxAudioWebBridge.dropFade(DxAudioWebBridge.streams[keys[showIndex]]);
                    }
                }
                DxAudioWebBridge.resumeContext();
            });
        },

        // A source that starts between two samples is interpolated, which is rough where chunks join.
        onSample: function (ctx, time) {
            return Math.ceil(time * ctx.sampleRate - 1e-6) / ctx.sampleRate;
        },

        stopSources: function (list) {
            for (var index = 0; index < list.length; ++index) {
                var source = list[index].source;
                source.onended = null;
                try {
                    source.stop();
                } catch (error) {}
                try {
                    source.disconnect();
                } catch (error) {}
            }
        },

        dropFade: function (stream) {
            DxAudioWebBridge.stopSources(stream.fadingSources);
            stream.fadingSources = [];
            stream.fadeOutEndTime = 0.0;
        },

        hideStream: function (stream, now) {
            if (!stream.started && !stream.pendingFadeIn) {
                return;
            }
            // A queue that did not start has nothing to fade, and must not start in the fade. This clock can be late,
            // so a chunk that is about to start counts as one that sounds.
            var sounds = stream.activeSources.length > 0 && stream.activeSources[0].startTime < now + DxAudioWebBridge.scheduleAheadSeconds;
            // A tab that hides again within a fade keeps the end of that fade, because its sources stop there.
            if (sounds || stream.fadingSources.length === 0 || now >= stream.fadeOutEndTime) {
                var available = sounds ? stream.lastEnd - now : 0.0;
                var fadeEnd = now + Math.min(DxAudioWebBridge.visibilityFadeSeconds, Math.max(0.0, available));
                var queued = [];
                for (var index = 0; index < stream.activeSources.length; ++index) {
                    var item = stream.activeSources[index];
                    if (item.startTime >= fadeEnd || item.endTime <= now) {
                        queued.push(item);
                    } else {
                        stream.fadingSources.push(item);
                        item.source.stop(fadeEnd);
                    }
                }
                stream.activeSources = queued;
                stream.fadeOutEndTime = fadeEnd;
            }
            DxAudioWebBridge.stopSources(stream.activeSources);
            stream.activeSources = [];
            stream.started = false;
            stream.pendingFadeIn = true;
            DxAudioWebBridge.rampTo(stream.visibility, 0.0, now, stream.fadeOutEndTime);
        },

        // Returns when the first chunk of a new queue starts.
        startQueue: function (stream, ctx, now, lead) {
            var start = DxAudioWebBridge.onSample(ctx, Math.max(now + lead, stream.fadeOutEndTime));
            if (now >= stream.fadeOutEndTime) {
                DxAudioWebBridge.settleLevels(stream, now);
                DxAudioWebBridge.setLevel(stream.visibility, stream.pendingFadeIn ? 0.0 : 1.0, now);
            }
            if (stream.pendingFadeIn) {
                stream.pendingFadeIn = false;
                DxAudioWebBridge.rampBetween(stream.visibility, 1.0, now, start, start + DxAudioWebBridge.visibilityFadeSeconds);
            }
            stream.started = true;
            return start;
        },

        stopStream: function (stream) {
            DxAudioWebBridge.stopSources(stream.activeSources);
            stream.activeSources = [];
            DxAudioWebBridge.dropFade(stream);
            stream.started = false;
            stream.pendingFadeIn = false;
            stream.totalFramesQueued = 0;
            DxAudioWebBridge.stopGraph(stream);
        },

        // A module costs a download, so it loads with the first voice that can use it.
        loadWorklet: function (ctx) {
            if (!DxAudioWebBridge.worklet) {
                var url = function (name) {
                    return DxAudioWebBridge.workletFolder + name + DxAudioWebBridge.workletQuery;
                };
                var module = fetch(url("dxaudio-worklet.wasm.gz"))
                    .then(function (response) {
                        if (!response.ok) {
                            throw new Error("The server answered " + response.status + " for " + response.url + ".");
                        }
                        return response.arrayBuffer();
                    })
                    .then(DxAudioWebBridge.unpack)
                    .then(WebAssembly.compile);
                DxAudioWebBridge.worklet = Promise.all([module, ctx.audioWorklet.addModule(url("dxaudio-worklet.js"))]).then(function (results) {
                    return results[0];
                });
            }
            return DxAudioWebBridge.worklet;
        },

        // Some servers unpack a .gz file on its way, so look at the bytes and not at the name.
        unpack: function (buffer) {
            var bytes = new Uint8Array(buffer);
            if (bytes[0] !== 0x1f || bytes[1] !== 0x8b) {
                return buffer;
            }
            return new Response(new Blob([buffer]).stream().pipeThrough(new DecompressionStream("gzip"))).arrayBuffer();
        },

        canRenderGraphs: function (ctx, stream) {
            return (
                DxAudioWebBridge.workletFolder !== "" &&
                DxAudioWebBridge.workletProblem === "" &&
                // A browser gives a worklet only to a page from https or from this computer.
                Boolean(ctx.audioWorklet) &&
                typeof AudioWorkletNode === "function" &&
                typeof DecompressionStream === "function" &&
                ctx.sampleRate === stream.sampleRate
            );
        },

        openGraph: function (stream, ctx, settings) {
            var graph = { state: "loading", node: null, queue: [], sent: 0, received: 0, expected: 0, pass: 0, waited: 0.0, lastCheck: Date.now() };
            graph.report = { frame: 0, time: 0.0, isMoving: false, isActive: false, gaps: 0 };
            stream.graph = graph;
            if (DxAudioWebBridge.mustWait()) {
                DxAudioWebBridge.callGraph(stream, ["hold"]);
            }
            DxAudioWebBridge.loadWorklet(ctx).then(
                function (module) {
                    if (stream.graph !== graph || graph.state !== "loading") {
                        return;
                    }
                    settings.module = module;
                    settings.channels = stream.channels;
                    settings.blockFrames = ctx.renderQuantumSize || 128;
                    try {
                        graph.node = new AudioWorkletNode(ctx, "dxaudio-voice", {
                            numberOfInputs: 0,
                            outputChannelCount: [stream.channels],
                            processorOptions: settings,
                        });
                    } catch (error) {
                        DxAudioWebBridge.failGraphs(error);
                        return;
                    }
                    graph.node.port.onmessage = function (event) {
                        DxAudioWebBridge.readGraph(graph, event.data);
                    };
                    graph.node.onprocessorerror = function () {
                        DxAudioWebBridge.failGraphs("The audio thread stopped.");
                    };
                    graph.node.connect(stream.nodes[0]);
                },
                DxAudioWebBridge.failGraphs
            );
        },

        readGraph: function (graph, report) {
            if (report.state === "failed") {
                DxAudioWebBridge.failGraphs(report.message);
                return;
            }
            if (report.state === "refused") {
                // The module goes on, so the other voices stay where they are.
                console.warn("DxAudio renders a live voice on the main thread. " + report.message);
                DxAudioWebBridge.failGraph(graph);
                return;
            }
            if (report.state === "ready" && graph.state === "loading") {
                graph.state = "ready";
                DxAudioWebBridge.sendCalls(graph);
            }
            graph.received = report.received;
            // After a stop, a report from before it can still arrive.
            if (report.pass === graph.pass) {
                graph.report = report;
            }
        },

        // All the voices of a page share one module, so a problem of one ends them all. They go on, on the main thread.
        failGraphs: function (error) {
            if (DxAudioWebBridge.workletProblem !== "") {
                return;
            }
            DxAudioWebBridge.workletProblem = String((error && error.message) || error);
            console.warn("DxAudio renders its live voices on the main thread. " + DxAudioWebBridge.workletProblem);
            var keys = Object.keys(DxAudioWebBridge.streams);
            for (var index = 0; index < keys.length; ++index) {
                var graph = DxAudioWebBridge.streams[keys[index]].graph;
                if (graph) {
                    DxAudioWebBridge.failGraph(graph);
                }
            }
        },

        failGraph: function (graph) {
            graph.state = "failed";
            DxAudioWebBridge.disconnectGraph(graph);
        },

        disconnectGraph: function (graph) {
            if (graph.node) {
                graph.node.port.onmessage = null;
                graph.node.onprocessorerror = null;
                graph.node.port.postMessage({ number: 0, calls: [["close"]] });
                graph.node.disconnect();
                graph.node = null;
            }
        },

        // The calls of one frame go out as one message after it, so that a level and the note that needs it arrive together.
        callGraph: function (stream, call) {
            var graph = stream && stream.graph;
            if (!graph || graph.state === "failed") {
                return;
            }
            if (graph.queue.push(call) === 1 && graph.state === "ready") {
                Promise.resolve().then(function () {
                    DxAudioWebBridge.sendCalls(graph);
                });
            }
        },

        // The next message can begin a source, so the graph counts as active until the audio thread has answered it.
        expectStart: function (stream, call) {
            if (stream && stream.graph) {
                stream.graph.expected = stream.graph.sent + 1;
                DxAudioWebBridge.callGraph(stream, call);
            }
        },

        sendCalls: function (graph) {
            if (graph.node && graph.queue.length > 0) {
                graph.node.port.postMessage({ number: ++graph.sent, calls: graph.queue });
                graph.queue = [];
            }
        },

        stopGraph: function (stream) {
            if (stream.graph) {
                ++stream.graph.pass;
                stream.underruns += stream.graph.report.gaps;
                stream.graph.expected = 0;
                stream.graph.report = { frame: 0, time: 0.0, isMoving: false, isActive: false, gaps: 0 };
                DxAudioWebBridge.callGraph(stream, ["stop", stream.graph.pass]);
            }
        },

        closeGraph: function (stream) {
            if (stream.graph) {
                DxAudioWebBridge.disconnectGraph(stream.graph);
                stream.graph = null;
            }
        },

        // The audio thread would play on while the game stands still.
        mustWait: function () {
            return DxAudioWebBridge.isHidden || DxAudioWebBridge.isFrozen;
        },

        holdGraphs: function () {
            var call = [DxAudioWebBridge.mustWait() ? "hold" : "release"];
            var keys = Object.keys(DxAudioWebBridge.streams);
            for (var index = 0; index < keys.length; ++index) {
                DxAudioWebBridge.callGraph(DxAudioWebBridge.streams[keys[index]], call);
            }
        },

        // The clock of the sound stands still while the browser suspends it. That is no gap.
        restartGraphClocks: function () {
            var keys = Object.keys(DxAudioWebBridge.streams);
            for (var index = 0; index < keys.length; ++index) {
                DxAudioWebBridge.callGraph(DxAudioWebBridge.streams[keys[index]], ["clock"]);
            }
        },

        // A server that never answers must not keep a voice silent. Before the first click a browser can hold the worklet back, so
        // only time in which the sound runs counts.
        checkGraphLoad: function (graph) {
            var now = Date.now();
            var elapsed = Math.min(now - graph.lastCheck, 250.0);
            graph.lastCheck = now;
            if (DxAudioWebBridge.isPaused()) {
                return;
            }
            graph.waited += elapsed * 0.001;
            if (DxAudioWebBridge.workletLoadSeconds < graph.waited) {
                DxAudioWebBridge.failGraphs("The worklet did not load in " + DxAudioWebBridge.workletLoadSeconds + " seconds.");
            }
        },

        bytesAt: function (pointer, length) {
            // An address above 2 GB arrives as a negative number.
            var start = pointer >>> 0;
            return HEAPU8.slice(start, start + length);
        },

        // A level keeps its own schedule, as points on a line. The browser cannot give it: AudioParam.value is late, and
        // cancelAndHoldAtTime is not in Firefox and adds no event when no ramp runs. A ramp starts at the event before it,
        // so without an event at its start the level jumps.
        createLevel: function (param, value, now) {
            var level = { param: param, points: [] };
            DxAudioWebBridge.setLevel(level, value, now);
            return level;
        },

        // Only for a stream with no sound, because it jumps.
        setLevel: function (level, value, now) {
            level.param.cancelScheduledValues(0.0);
            level.param.setValueAtTime(value, now);
            level.points = [{ time: now, value: value }];
        },

        // For a stream that is about to sound. Chrome can skip a ramp that ran in silence.
        settleLevels: function (stream, now) {
            var levels = [stream.volume, stream.left, stream.right];
            for (var index = 0; index < levels.length; ++index) {
                DxAudioWebBridge.setLevel(levels[index], levels[index].points[levels[index].points.length - 1].value, now);
            }
        },

        levelAt: function (level, time) {
            var points = level.points;
            for (var index = points.length - 1; index >= 0; --index) {
                var from = points[index];
                if (from.time <= time) {
                    var to = points[index + 1];
                    return to ? from.value + ((to.value - from.value) * (time - from.time)) / (to.time - from.time) : from.value;
                }
            }
            return points[0].value;
        },

        rampTo: function (level, target, now, end) {
            var start = Math.min(now + DxAudioWebBridge.scheduleAheadSeconds, now + (end - now) * 0.5);
            DxAudioWebBridge.rampBetween(level, target, now, start, end);
        },

        rampBetween: function (level, target, now, start, end) {
            var value = DxAudioWebBridge.levelAt(level, start);
            // Add the start first. It is on the old line, so a block that renders between these calls does not change.
            level.param.linearRampToValueAtTime(value, start);
            // Firefox rounds each time to a sample, so a cancel from less than one sample later removes the start too.
            level.param.cancelScheduledValues(start + 1.0 / DxAudioWebBridge.context.sampleRate);
            level.param.linearRampToValueAtTime(target, end);
            var kept = [];
            for (var index = 0; index < level.points.length; ++index) {
                var next = level.points[index + 1];
                if (level.points[index].time < start && !(next && next.time <= now)) {
                    kept.push(level.points[index]);
                }
            }
            kept.push({ time: start, value: value }, { time: end, value: target });
            level.points = kept;
        },

        changeLevel: function (level, target, now) {
            var start = now + DxAudioWebBridge.scheduleAheadSeconds;
            DxAudioWebBridge.rampBetween(level, target, now, start, start + 0.005);
        },
    },

    DxAudioWebCreateStream: function (sampleRate, channels, leadSeconds) {
        if (sampleRate <= 0 || (channels !== 1 && channels !== 2)) {
            return 0;
        }
        var ctx = DxAudioWebBridge.ensureContext(sampleRate);
        if (!ctx) {
            return 0;
        }
        var clampedLead = leadSeconds;
        if (!(clampedLead >= 0.01)) {
            clampedLead = 0.01;
        } else if (clampedLead > 0.5) {
            clampedLead = 0.5;
        }
        var now = ctx.currentTime;
        var gainNode = ctx.createGain();
        var visibilityGainNode = ctx.createGain();
        // The balance of NativeLiveAudioRingSink. A StereoPannerNode adds one side to the other, and turns a mono stream down.
        var splitter = ctx.createChannelSplitter(2);
        var leftGainNode = ctx.createGain();
        var rightGainNode = ctx.createGain();
        var merger = ctx.createChannelMerger(2);
        visibilityGainNode.channelCount = 2;
        visibilityGainNode.channelCountMode = "explicit";
        gainNode.connect(visibilityGainNode);
        visibilityGainNode.connect(splitter);
        splitter.connect(leftGainNode, 0);
        splitter.connect(rightGainNode, 1);
        leftGainNode.connect(merger, 0, 0);
        rightGainNode.connect(merger, 0, 1);
        merger.connect(ctx.destination);
        var handle = DxAudioWebBridge.nextHandle++;
        DxAudioWebBridge.streams[handle] = {
            sampleRate: sampleRate,
            channels: channels,
            leadSeconds: clampedLead,
            nodes: [gainNode, visibilityGainNode, splitter, leftGainNode, rightGainNode, merger],
            volume: DxAudioWebBridge.createLevel(gainNode.gain, 1.0, now),
            visibility: DxAudioWebBridge.createLevel(visibilityGainNode.gain, 1.0, now),
            left: DxAudioWebBridge.createLevel(leftGainNode.gain, 1.0, now),
            right: DxAudioWebBridge.createLevel(rightGainNode.gain, 1.0, now),
            started: false,
            pendingFadeIn: false,
            lastEnd: 0.0,
            underruns: 0,
            totalFramesQueued: 0,
            activeSources: [],
            fadingSources: [],
            fadeOutEndTime: 0.0,
            graph: null,
        };
        return handle;
    },

    DxAudioWebPushInterleaved: function (handle, floatPtr, frameCount, channels) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || frameCount <= 0 || channels !== stream.channels) {
            return -1.0;
        }
        if (DxAudioWebBridge.isHidden || DxAudioWebBridge.readHidden()) {
            return -1.0;
        }
        DxAudioWebBridge.resumeContext();
        var now = ctx.currentTime;
        var buffer = ctx.createBuffer(channels, frameCount, stream.sampleRate);
        var baseIndex = floatPtr >>> 2;
        if (channels === 1) {
            buffer.getChannelData(0).set(HEAPF32.subarray(baseIndex, baseIndex + frameCount));
        } else {
            var left = buffer.getChannelData(0);
            var right = buffer.getChannelData(1);
            for (var frame = 0; frame < frameCount; ++frame) {
                var offset = baseIndex + frame * 2;
                left[frame] = HEAPF32[offset];
                right[frame] = HEAPF32[offset + 1];
            }
        }
        var initialLead = Math.min(stream.leadSeconds * 0.4, 0.03);
        var nextTime = stream.lastEnd;
        if (!stream.started || stream.lastEnd < now) {
            stream.underruns += stream.started ? 1 : 0;
            nextTime = DxAudioWebBridge.startQueue(stream, ctx, now, initialLead);
        }
        var source = ctx.createBufferSource();
        source.buffer = buffer;
        source.connect(stream.nodes[0]);
        var entry = {
            source: source,
            startTime: nextTime,
            endTime: nextTime + buffer.duration,
            startFrame: stream.totalFramesQueued,
        };
        stream.activeSources.push(entry);
        source.onended = function () {
            var activeIndex = stream.activeSources.indexOf(entry);
            if (activeIndex >= 0) {
                stream.activeSources.splice(activeIndex, 1);
            }
            var fadingIndex = stream.fadingSources.indexOf(entry);
            if (fadingIndex >= 0) {
                stream.fadingSources.splice(fadingIndex, 1);
            }
            try {
                source.disconnect();
            } catch (error) {}
        };
        source.start(nextTime);
        stream.lastEnd = entry.endTime;
        stream.totalFramesQueued += frameCount;
        return Math.max(0.0, stream.lastEnd - ctx.currentTime);
    },

    DxAudioWebGetBufferedSeconds: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed") {
            return -1.0;
        }
        if (!stream.started) {
            return 0.0;
        }
        return Math.max(0.0, stream.lastEnd - ctx.currentTime);
    },

    DxAudioWebGetUnderrunCount: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        return stream ? stream.underruns + (stream.graph ? stream.graph.report.gaps : 0) : 0;
    },

    DxAudioWebGetContextTime: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed") {
            return -1.0;
        }
        return ctx.currentTime;
    },

    DxAudioWebIsPaused: function () {
        return DxAudioWebBridge.isPaused() ? 1 : 0;
    },

    DxAudioWebSetFrozen: function (frozen) {
        DxAudioWebBridge.isFrozen = frozen !== 0;
        DxAudioWebBridge.holdGraphs();
    },

    DxAudioWebSetVolume: function (handle, volume) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || !(volume === volume)) {
            return 0;
        }
        var clamped = volume < 0.0 ? 0.0 : volume > 1.0 ? 1.0 : volume;
        DxAudioWebBridge.changeLevel(stream.volume, clamped, ctx.currentTime);
        return 1;
    },

    DxAudioWebSetPan: function (handle, pan) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || !(pan === pan)) {
            return 0;
        }
        var clamped = pan < -1.0 ? -1.0 : pan > 1.0 ? 1.0 : pan;
        DxAudioWebBridge.changeLevel(stream.left, clamped > 0.0 ? 1.0 - clamped : 1.0, ctx.currentTime);
        DxAudioWebBridge.changeLevel(stream.right, clamped < 0.0 ? 1.0 + clamped : 1.0, ctx.currentTime);
        return 1;
    },

    DxAudioWebFlushAfter: function (handle, keepSeconds) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed") {
            return -1.0;
        }
        var cutoff = ctx.currentTime + (keepSeconds >= 0.008 ? keepSeconds : 0.008);
        var kept = [];
        var cut = [];
        for (var index = 0; index < stream.activeSources.length; ++index) {
            var item = stream.activeSources[index];
            (item.startTime >= cutoff ? cut : kept).push(item);
        }
        if (cut.length > 0) {
            // The next push goes on here, also when no chunk has played yet. A new queue for each flush would never play.
            stream.lastEnd = cut[0].startTime;
            stream.totalFramesQueued = cut[0].startFrame;
            stream.activeSources = kept;
            DxAudioWebBridge.stopSources(cut);
        }
        return stream.totalFramesQueued;
    },

    DxAudioWebStopStream: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (stream) {
            DxAudioWebBridge.stopStream(stream);
        }
    },

    DxAudioWebDestroyStream: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (!stream) {
            return;
        }
        DxAudioWebBridge.stopStream(stream);
        DxAudioWebBridge.closeGraph(stream);
        for (var index = 0; index < stream.nodes.length; ++index) {
            stream.nodes[index].disconnect();
        }
        delete DxAudioWebBridge.streams[handle];
    },

    DxAudioWebSetWorkletFolder: function (folderPtr, queryPtr) {
        DxAudioWebBridge.workletFolder = UTF8ToString(folderPtr);
        DxAudioWebBridge.workletQuery = UTF8ToString(queryPtr);
    },

    DxAudioWebOpenGraph: function (handle, documentPtr, documentLength, seedLow, seedHigh, totalFrames, parameterCapacity) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || !DxAudioWebBridge.canRenderGraphs(ctx, stream)) {
            return 0;
        }
        DxAudioWebBridge.openGraph(stream, ctx, {
            document: DxAudioWebBridge.bytesAt(documentPtr, documentLength),
            seedLow: seedLow,
            seedHigh: seedHigh,
            totalFrames: totalFrames,
            parameterCapacity: parameterCapacity,
        });
        return 1;
    },

    // Returns the values of LiveGraphState.
    DxAudioWebGetGraphState: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (!stream || !stream.graph) {
            return 3;
        }
        if (stream.graph.state === "loading") {
            DxAudioWebBridge.checkGraphLoad(stream.graph);
        }
        return stream.graph.state === "loading" ? 1 : stream.graph.state === "ready" ? 2 : 3;
    },

    DxAudioWebGetGraphFrame: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (!stream || !stream.graph) {
            return 0.0;
        }
        var report = stream.graph.report;
        // One graph frame plays for each frame of the sound, so a report stays true until the graph starts or stops.
        var played = report.isMoving ? (DxAudioWebBridge.context.currentTime - report.time) * stream.sampleRate : 0.0;
        return report.frame + Math.max(0.0, played);
    },

    DxAudioWebIsGraphActive: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (!stream || !stream.graph) {
            return 0;
        }
        return stream.graph.report.isActive || stream.graph.received < stream.graph.expected ? 1 : 0;
    },

    DxAudioWebBindGraph: function (handle, parameter) {
        DxAudioWebBridge.callGraph(DxAudioWebBridge.streams[handle], ["bind", parameter]);
    },

    DxAudioWebExpectGraphStart: function (handle, frame) {
        DxAudioWebBridge.expectStart(DxAudioWebBridge.streams[handle], ["expect", frame]);
    },

    DxAudioWebPostGraph: function (handle, parameter, value) {
        DxAudioWebBridge.callGraph(DxAudioWebBridge.streams[handle], ["post", parameter, value]);
    },

    DxAudioWebRepeatGraph: function (handle, parameter, frame) {
        DxAudioWebBridge.callGraph(DxAudioWebBridge.streams[handle], ["repeat", parameter, frame]);
    },

    DxAudioWebRestoreGraph: function (handle, parameter, value) {
        DxAudioWebBridge.callGraph(DxAudioWebBridge.streams[handle], ["restore", parameter, value]);
    },

    DxAudioWebScheduleGraph: function (handle, parameter, frame, value) {
        DxAudioWebBridge.callGraph(DxAudioWebBridge.streams[handle], ["schedule", parameter, frame, value]);
    },

    DxAudioWebStartGraph: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (stream) {
            DxAudioWebBridge.settleLevels(stream, DxAudioWebBridge.context.currentTime);
            DxAudioWebBridge.expectStart(stream, ["start"]);
        }
    },

    DxAudioWebAddGraphParameter: function (handle, nodePtr, nodeLength, keyPtr, keyLength) {
        DxAudioWebBridge.callGraph(DxAudioWebBridge.streams[handle], [
            "parameter",
            DxAudioWebBridge.bytesAt(nodePtr, nodeLength),
            DxAudioWebBridge.bytesAt(keyPtr, keyLength),
        ]);
    },
};

autoAddDeps(DxAudioWebBridgeLibrary, "$DxAudioWebBridge");
mergeInto(LibraryManager.library, DxAudioWebBridgeLibrary);
