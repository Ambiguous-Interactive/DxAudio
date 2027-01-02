/*
    Web Audio shim for the WebGL drive lane (PLAN.md W-CI, W1, and E6).
    The drive step injects this file before Unity's loader, and it records every
    Web Audio surface the player touches into `window.__audioReport`:

      - AudioContext creation, sample rate, and running state
      - `createBuffer` calls with the buffer RMS (the input side)
      - `AudioBufferSourceNode.start` and `.stop` calls with the scheduled time,
        lead, buffer RMS, active phase, and cancellation state
      - script-processor output blocks, worklet modules, and worklet nodes
      - live-control metrics during the `live` phase (gaps, overlaps,
        underruns, lead, parameter-change onset latency on the live clock)
      - tab hide/show metrics during the `live-visibility` phase (stale
        pre-hide audio, hidden pushes, resume latency and the level after it)
      - the sound of a voice on the audio thread while the page has no focus

    The live phases are also heard: `report.output` comes from the samples that
    the bridge sends to the speakers, which a small worklet reads behind its last
    node. A voice on the audio thread queues no buffers, so only this shows its
    gaps, its clicks and the delay of a change. The shim then blocks the page for
    250 ms once, which such a voice must not notice.

    Measured limitation: buffer-source and script-processor levels read the
    PCM Unity hands to Web Audio (Unity mixes voices, including per-voice
    volume, inside its WASM audio engine), not samples captured after the graph.
    A hypothetical downstream mute this shim cannot see would read as audible.
    `webgl_bridge_render.js` measures the bridge's output after its level nodes.

    It also watches the console for the smoke player's `dxaudio-web-smoke`
    markers, so the driver can read which cues played, phase transitions, live
    telemetry, and whether the sequence finished from one JSON document over
    the DevTools protocol. The file stays a plain script without modules because
    it loads before Unity's generated loader script and must not depend on
    anything Unity provides.
*/
(function () {
    "use strict";
    var install = function () {
        if (window.__audioReport) {
            return;
        }
        var report = {
            userAgent: String(navigator.userAgent),
            phase: "inert",
            started: 0,
            underruns: 0,
            rms: 0.0,
            contexts: [],
            events: [],
            droppedEvents: 0,
            processors: 0,
            worklets: 0,
            played: { dry: false, shaped: false },
            synthetic: null,
            drums: {},
            live: null,
            output: null,
            visibility: null,
            focus: null,
            done: false,
            errors: [],
        };
        window.__audioReport = report;
        var eventLimit = 8192;
        var liveStarts = [];
        var liveContext = null;
        var visSources = [];
        var visRingLimit = 64;
        var visActive = false;

        function ensureSyntheticReport() {
            if (report.synthetic) {
                return report.synthetic;
            }
            report.synthetic = {
                played: false,
                supportsPerBlockDsp: null,
                warmClips: 0,
                started: 0,
                peakRms: 0.0,
                // The loudest clip buffer the synthetic phase started, apart
                // from mixed script-processor output, and what the player
                // rendered for it.
                clipRms: 0.0,
                clipSeconds: 0.0,
                expectedRms: null,
                expectedSeconds: null,
            };
            return report.synthetic;
        }

        function ensureLiveReport() {
            if (report.live) {
                return report.live;
            }
            report.live = {
                ok: false,
                option: "",
                started: 0,
                canceled: 0,
                underruns: 0,
                gaps: 0,
                overlaps: 0,
                maxGapMs: 0.0,
                peakRms: 0.0,
                maxLeadMs: 0.0,
                preChangeRms: 0.0,
                postChangeRms: 0.0,
                paramChangeTime: -1.0,
                paramAudibleTime: -1.0,
                paramLatencyMs: -1.0,
                p95CpuMs: -1.0,
                peakCpuMs: -1.0,
                durationSeconds: 0.0,
                reportedLeadMs: -1.0,
                reportedUnderruns: 0,
                reportedFlushes: 0,
                reportedChunks: 0,
                // Null until the player tells where the voice renders.
                audioThread: null,
                startMs: -1.0,
                stallMs: 0.0,
            };
            return report.live;
        }

        function ensureVisibilityReport() {
            if (report.visibility) {
                return report.visibility;
            }
            report.visibility = {
                ok: false,
                ready: false,
                triggered: false,
                mode: "",
                hideSeconds: 0.0,
                hideCount: 0,
                showCount: 0,
                hideContextTime: -1.0,
                showContextTime: -1.0,
                hiddenWallSeconds: 0.0,
                pushedWhileHidden: 0,
                preHideAudioAfterShow: 0,
                resumeLatencyMs: -1.0,
                postShowRms: 0.0,
                underrunsBefore: 0,
                underrunsAfter: 0,
                underrunsDelta: 0,
            };
            return report.visibility;
        }

        // One entry for each render block: its context time, its RMS level and its largest second difference.
        var heard = { context: null, times: [], levels: [], steps: [] };
        var earSource =
            "registerProcessor('dxaudio-ear', class extends AudioWorkletProcessor {" +
            " constructor() { super(); this.last = [0, 0, 0, 0]; this.silence = new Float32Array(128); this.start = []; this.pending = []; }" +
            " process(inputs) { var energy = 0, step = 0, count = 0; for (var c = 0; c < 2; ++c) { var x = inputs[0][c] || this.silence;" +
            " var a = this.last[2 * c], b = this.last[2 * c + 1]; for (var i = 0; i < x.length; ++i) { var d = Math.abs(x[i] - 2 * b + a);" +
            " if (d > step) step = d; energy += x[i] * x[i]; a = b; b = x[i]; } count += x.length; this.last[2 * c] = a; this.last[2 * c + 1] = b; }" +
            " this.pending.push(currentTime, Math.sqrt(energy / count), step);" +
            " if (this.pending.length >= 96) { this.port.postMessage(this.pending); this.pending = []; } return true; } });";

        function listenTo(context, node, connect) {
            heard.context = context;
            report.output = { listened: false, error: "" };
            context.audioWorklet
                .addModule(URL.createObjectURL(new Blob([earSource], { type: "text/javascript" })))
                .then(function () {
                    var ear = new NativeWorkletNode(context, "dxaudio-ear", { channelCount: 2, channelCountMode: "explicit", numberOfOutputs: 0 });
                    ear.port.onmessage = function (event) {
                        var click = ensureLiveReport().click;
                        if (click && report.output.firstSoundAfterClickMs === undefined && event.data.some((value, index) => index % 3 === 1 && value > 0.01)) {
                            report.output.firstSoundAfterClickMs = nowWallMs() - click.wallMs;
                        }
                        for (var index = 0; index < event.data.length; index += 3) {
                            heard.times.push(event.data[index]);
                            heard.levels.push(event.data[index + 1]);
                            heard.steps.push(event.data[index + 2]);
                        }
                    };
                    connect.call(node, ear);
                    report.output.listened = true;
                })
                .catch(function (error) {
                    report.output.error = String(error);
                });
        }

        function finalizeOutputReport() {
            var output = report.output;
            var live = report.live;
            if (!output || !live || heard.times.length === 0) {
                return;
            }
            var hearing = 0.01;
            var vis = report.visibility;
            var changeTime = live.paramChangeTime;
            var hideTime = vis ? vis.hideContextTime : -1.0;
            var showTime = vis ? vis.showContextTime : -1.0;
            var first = heard.levels.findIndex((level) => level > hearing);
            output.firstSoundTime = first < 0 ? -1.0 : heard.times[first];
            output.liveBlocks = 0;
            output.silentLiveBlocks = 0;
            output.changeMs = -1.0;
            output.levelBeforeChange = 0.0;
            output.hiddenLevel = 0.0;
            output.hiddenBlocks = 0;
            output.resumeMs = -1.0;
            output.shownLevel = 0.0;
            var focus = report.focus;
            var loudest = { live: 0.0, change: 0.0, visibility: 0.0, focus: 0.0 };
            for (var index = Math.max(first, 0); index < heard.times.length; ++index) {
                var time = heard.times[index];
                var level = heard.levels[index];
                var step = heard.steps[index];
                if (time < output.liveEndTime) {
                    output.liveBlocks += 1;
                    output.silentLiveBlocks += level > hearing ? 0 : 1;
                    if (time < changeTime && level > output.levelBeforeChange) {
                        output.levelBeforeChange = level;
                    }
                    if (output.changeMs < 0.0 && time >= changeTime && level > output.levelBeforeChange * 1.8) {
                        output.changeMs = Math.max(0.0, time - changeTime) * 1000.0;
                    }
                    // The new level starts at once, so that its own step is no click. The first block holds the start of the tone.
                    var part = time >= changeTime - 0.01 && time < changeTime + 0.1 ? "change" : "live";
                    if (index > first) {
                        loudest[part] = Math.max(loudest[part], step);
                    }
                } else if (vis && time < output.visibilityEndTime) {
                    loudest.visibility = Math.max(loudest.visibility, step);
                    if (hideTime >= 0.0 && time > hideTime + 0.15 && (showTime < 0.0 || time < showTime)) {
                        output.hiddenBlocks += 1;
                        output.hiddenLevel = Math.max(output.hiddenLevel, level);
                    }
                    if (showTime >= 0.0 && time >= showTime) {
                        if (output.resumeMs < 0.0 && level > hearing) {
                            output.resumeMs = (time - showTime) * 1000.0;
                        }
                        output.shownLevel = Math.max(output.shownLevel, level);
                    }
                } else if (focus && time >= focus.startTime && time < focus.endTime) {
                    loudest.focus = Math.max(loudest.focus, step);
                    if (time > focus.lostTime + 0.15 && time < focus.foundTime) {
                        focus.waitingBlocks += 1;
                        focus.waitingLevel = Math.max(focus.waitingLevel, level);
                    } else if (time < focus.lostTime) {
                        focus.silentBlocks += level > hearing ? 0 : 1;
                    } else if (time >= focus.foundTime) {
                        focus.foundLevel = Math.max(focus.foundLevel, level);
                    }
                }
            }
            if (focus) {
                focus.stepDbfs = 20.0 * Math.log10(Math.max(loudest.focus, 1e-6));
            }
            output.liveStepDbfs = 20.0 * Math.log10(Math.max(loudest.live, 1e-6));
            output.changeStepDbfs = 20.0 * Math.log10(Math.max(loudest.change, 1e-6));
            output.visibilityStepDbfs = 20.0 * Math.log10(Math.max(loudest.visibility, 1e-6));
        }

        // A browser without a rule for the first click runs the sound already.
        function noteFirstClick() {
            if (report.phase === "live" && liveContext && !ensureLiveReport().click) {
                ensureLiveReport().click = { state: liveContext.state, wallMs: nowWallMs() };
            }
        }

        // A frame that takes this long must not interrupt a voice on the audio thread.
        function stallPage() {
            var start = nowWallMs();
            while (nowWallMs() - start < 250.0) {}
            report.live.stallMs = nowWallMs() - start;
        }

        // Takes the focus from the canvas, where the player goes on, and then from the page for 1.5 s, where it stands still.
        function loseFocus() {
            var now = function () {
                return heard.context ? heard.context.currentTime : 0.0;
            };
            var focus = {
                ok: false,
                startTime: now(),
                lostTime: 1e9,
                foundTime: 1e9,
                endTime: 1e9,
                silentBlocks: 0,
                waitingBlocks: 0,
                waitingLevel: 0.0,
                foundLevel: 0.0,
                stepDbfs: 0.0,
                underruns: -1,
            };
            report.focus = focus;
            var canvas = document.querySelector("canvas");
            if (canvas) {
                canvas.dispatchEvent(new FocusEvent("blur"));
            }
            setTimeout(function () {
                focus.lostTime = now();
                window.dispatchEvent(new FocusEvent("blur"));
                setTimeout(function () {
                    focus.foundTime = now();
                    window.dispatchEvent(new FocusEvent("focus"));
                }, 1500);
            }, 500);
        }

        function nowWallMs() {
            if (typeof performance !== "undefined" && typeof performance.now === "function") {
                return performance.now();
            }
            return Date.now();
        }

        function finalizeVisibilityReport() {
            var vis = report.visibility;
            if (!vis) {
                return;
            }
            vis.underrunsDelta = Math.max(0, vis.underrunsAfter - vis.underrunsBefore);
            var showT = vis.showContextTime;
            var preAfterShow = 0;
            var firstPost = null;
            var postPeakRms = 0.0;
            for (var index = 0; index < visSources.length; ++index) {
                var item = visSources[index];
                if (item.preHide && showT >= 0.0) {
                    var endTime = Math.min(item.when + item.duration, item.stopTime);
                    var disconnectedBeforeShow = typeof item.disconnectedAt === "number" && item.disconnectedAt <= showT + 1e-4;
                    if (!disconnectedBeforeShow && endTime > showT + 1e-4) {
                        preAfterShow += 1;
                    }
                }
                if (item.postShow && !item.canceled) {
                    if (firstPost === null || item.when < firstPost.when) {
                        firstPost = item;
                    }
                    if (item.rms > postPeakRms) {
                        postPeakRms = item.rms;
                    }
                }
            }
            vis.preHideAudioAfterShow = preAfterShow;
            if (firstPost !== null && showT >= 0.0) {
                var ctxLatencyMs = (firstPost.when - showT) * 1000.0;
                var wallLatencyMs = ctxLatencyMs;
                if (typeof vis.__showWallMs === "number" && typeof firstPost.pushWallMs === "number") {
                    wallLatencyMs = firstPost.pushWallMs - vis.__showWallMs + Math.max(0.0, (firstPost.when - firstPost.pushCtxNow) * 1000.0);
                }
                vis.resumeLatencyMs = Math.max(ctxLatencyMs, wallLatencyMs);
            }
            vis.postShowRms = postPeakRms;
            delete vis.__showWallMs;
        }

        var lastDrum = null;
        function captureDrums(phase, source) {
            var buffer = source.buffer;
            var pcm = drumPcm(buffer);
            var entry = report.drums[phase];
            if (!entry) {
                entry = { starts: 1, resumes: 0, rate: buffer.sampleRate, channels: buffer.numberOfChannels, pcm: pcm };
                report.drums[phase] = entry;
            } else if (
                // Unity can pause a baked clip and resume it on a new source node.
                // Only coalesce the stopped play if every sample is unchanged.
                phase.endsWith("-baked") &&
                lastDrum.phase === phase &&
                lastDrum.stopped &&
                lastDrum.buffer === buffer &&
                lastDrum.source.context === source.context &&
                pcm &&
                entry.pcm === pcm
            ) {
                entry.resumes += 1;
            } else {
                entry.starts += 1;
            }
            lastDrum = { phase: phase, buffer: buffer, source: source, stopped: false };
        }

        function drumPcm(buffer) {
            if (buffer.length !== 96000 || buffer.numberOfChannels !== 1) {
                return null;
            }
            // Copy the exact samples at start. A later stop can release the Web Audio buffer.
            var channel = buffer.getChannelData(0);
            var bytes = new Uint8Array(channel.byteLength);
            var view = new DataView(bytes.buffer);
            for (var i = 0; i < channel.length; i += 1) {
                view.setFloat32(i * 4, channel[i], true);
            }
            var binary = "";
            for (var offset = 0; offset < bytes.length; offset += 8192) {
                binary += String.fromCharCode.apply(null, bytes.subarray(offset, offset + 8192));
            }
            return btoa(binary);
        }

        function bufferRms(buffer) {
            var total = 0.0;
            var count = 0;
            for (var channel = 0; channel < buffer.numberOfChannels; ++channel) {
                var data = buffer.getChannelData(channel);
                for (var index = 0; index < data.length; ++index) {
                    var sample = data[index];
                    total += sample * sample;
                }
                count += data.length;
            }
            return count > 0 ? Math.sqrt(total / count) : 0.0;
        }

        function note(event) {
            if ((event.phase === "live" || event.phase === "live-visibility") && (event.kind === "buffer" || event.kind === "start") && report.events.length >= 512) {
                return;
            }
            if (report.events.length >= eventLimit) {
                report.droppedEvents += 1;
                return;
            }
            report.events.push(event);
        }

        function noteRms(value) {
            if (value > report.rms) {
                report.rms = value;
            }
        }

        function trackContext(kind, context) {
            var entry = { kind: kind, sampleRate: context.sampleRate, state: context.state };
            report.contexts.push(entry);
            context.onstatechange = function () {
                entry.state = context.state;
            };
        }

        function parseMarkerJson(text) {
            var markerIndex = text.indexOf("dxaudio-web-smoke");
            if (markerIndex < 0) {
                return null;
            }
            var lineEnd = text.indexOf("\n", markerIndex);
            var line = lineEnd >= 0 ? text.slice(markerIndex, lineEnd) : text.slice(markerIndex);
            var openBrace = line.indexOf("{");
            if (openBrace < 0) {
                return null;
            }
            var depth = 0;
            var inString = false;
            var escaped = false;
            var closeBrace = -1;
            for (var index = openBrace; index < line.length; ++index) {
                var ch = line[index];
                if (inString) {
                    if (escaped) {
                        escaped = false;
                    } else if (ch === "\\") {
                        escaped = true;
                    } else if (ch === '"') {
                        inString = false;
                    }
                    continue;
                }
                if (ch === '"') {
                    inString = true;
                } else if (ch === "{") {
                    depth += 1;
                } else if (ch === "}") {
                    depth -= 1;
                    if (depth === 0) {
                        closeBrace = index;
                        break;
                    }
                }
            }
            if (closeBrace <= openBrace) {
                return null;
            }
            try {
                return JSON.parse(line.slice(openBrace, closeBrace + 1));
            } catch (error) {
                return null;
            }
        }

        function finalizeLiveReport() {
            var live = report.live;
            if (!live) {
                return;
            }
            var active = [];
            for (var index = 0; index < liveStarts.length; ++index) {
                var entry = liveStarts[index];
                if (!entry.canceled) {
                    active.push(entry);
                }
            }
            active.sort(function (left, right) {
                return left.when - right.when;
            });
            live.started = active.length;
            var peakRms = 0.0;
            var maxLeadMs = 0.0;
            var gaps = 0;
            var overlaps = 0;
            var maxGapMs = 0.0;
            var preRms = 0.0;
            var postRms = 0.0;
            for (var i = 0; i < active.length; ++i) {
                var current = active[i];
                if (current.rms > peakRms) {
                    peakRms = current.rms;
                }
                if (current.leadMs > maxLeadMs) {
                    maxLeadMs = current.leadMs;
                }
                if (i > 0) {
                    var previous = active[i - 1];
                    var gapMs = (current.when - (previous.when + previous.duration)) * 1000.0;
                    if (gapMs > 2.0) {
                        gaps += 1;
                        if (gapMs > maxGapMs) {
                            maxGapMs = gapMs;
                        }
                    } else if (gapMs < -2.0) {
                        overlaps += 1;
                    }
                }
                if (live.paramChangeTime >= 0.0 && current.when < live.paramChangeTime && current.rms > preRms) {
                    preRms = current.rms;
                }
            }
            if (live.paramChangeTime >= 0.0) {
                var stepThreshold = preRms > 0.0 ? preRms * 1.8 : 0.35;
                for (var j = 0; j < active.length; ++j) {
                    var candidate = active[j];
                    if (candidate.when >= live.paramChangeTime && candidate.rms >= stepThreshold) {
                        if (live.paramAudibleTime < 0.0) {
                            live.paramAudibleTime = candidate.when;
                            live.paramLatencyMs = (candidate.when - live.paramChangeTime) * 1000.0;
                        }
                        if (candidate.rms > postRms) {
                            postRms = candidate.rms;
                        }
                    }
                }
            }
            live.peakRms = peakRms;
            live.maxLeadMs = maxLeadMs;
            live.gaps = gaps;
            live.overlaps = overlaps;
            live.maxGapMs = maxGapMs;
            live.preChangeRms = preRms;
            live.postChangeRms = postRms;
        }

        var NativeWorkletNode = window.AudioWorkletNode;
        // The bridge starts the sound with the same event, so note the state before it does.
        window.addEventListener("pointerdown", noteFirstClick, true);
        var audioNodeProto = window.AudioNode ? AudioNode.prototype : null;
        if (audioNodeProto && audioNodeProto.connect) {
            var nativeConnect = audioNodeProto.connect;
            audioNodeProto.connect = function (target) {
                var result = nativeConnect.apply(this, arguments);
                if (report.phase === "live" && !heard.context && target === this.context.destination && this.context.audioWorklet) {
                    liveContext = this.context;
                    listenTo(this.context, this, nativeConnect);
                }
                return result;
            };
        }
        if (audioNodeProto && audioNodeProto.disconnect) {
            var nativeDisconnect = audioNodeProto.disconnect;
            audioNodeProto.disconnect = function () {
                var result = nativeDisconnect.apply(this, arguments);
                if (this.__dxVisEntry && this.context && typeof this.__dxVisEntry.disconnectedAt !== "number") {
                    this.__dxVisEntry.disconnectedAt = this.context.currentTime;
                }
                return result;
            };
        }

        if (window.AudioContext) {
            var NativeAudioContext = window.AudioContext;
            // Safari makes no sound before the first click, but its test browser does. `holdSound` in the URL brings the rule back.
            var holdsSound = typeof location !== "undefined" && /[?&]holdSound=1/.test(location.search);
            if (holdsSound) {
                window.addEventListener("pointerdown", () => (holdsSound = false), true);
            }
            window.AudioContext = class extends NativeAudioContext {
                constructor() {
                    super(...arguments);
                    trackContext("live", this);
                    if (holdsSound) {
                        super.suspend();
                    }
                }
                resume() {
                    return holdsSound ? Promise.reject(new Error("The page had no click.")) : super.resume();
                }
            };
        }
        if (window.OfflineAudioContext) {
            var NativeOfflineAudioContext = window.OfflineAudioContext;
            window.OfflineAudioContext = class extends NativeOfflineAudioContext {
                constructor() {
                    super(...arguments);
                    trackContext("offline", this);
                }
            };
        }

        var base = window.BaseAudioContext ? BaseAudioContext.prototype : null;
        if (base && base.createBuffer) {
            var nativeCreateBuffer = base.createBuffer;
            base.createBuffer = function () {
                var buffer = nativeCreateBuffer.apply(this, arguments);
                var rms = bufferRms(buffer);
                note({
                    kind: "buffer",
                    phase: report.phase,
                    rms: rms,
                    duration: buffer.duration,
                    channels: buffer.numberOfChannels,
                    sampleRate: buffer.sampleRate,
                });
                noteRms(rms);
                return buffer;
            };
        }

        var sourcePrototype = window.AudioBufferSourceNode ? AudioBufferSourceNode.prototype : null;
        if (sourcePrototype && sourcePrototype.start) {
            var nativeStart = sourcePrototype.start;
            sourcePrototype.start = function (when) {
                // Record only starts the native call accepted: a rejected
                // start never plays and must not enter the measurement.
                var result = nativeStart.apply(this, arguments);
                var context = this.context;
                var now = context ? context.currentTime : 0.0;
                var scheduled = typeof when === "number" ? when : now;
                var rms = this.buffer ? bufferRms(this.buffer) : 0.0;
                var duration = this.buffer ? this.buffer.duration : 0.0;
                var phase = report.phase;
                var leadMs = Math.max(0.0, (scheduled + duration - now) * 1000.0);
                var entry = {
                    kind: "start",
                    phase: phase,
                    when: scheduled,
                    rms: rms,
                    duration: duration,
                    channels: this.buffer ? this.buffer.numberOfChannels : 0,
                    sampleRate: this.buffer ? this.buffer.sampleRate : 0,
                    leadMs: leadMs,
                    canceled: false,
                };
                this.__dxAudioEvent = entry;
                note(entry);
                report.started += 1;
                noteRms(rms);
                if (this.buffer && /^(tight|open)-(baked|bridge)$/.test(phase)) {
                    captureDrums(phase, this);
                }
                if (phase === "synthetic") {
                    var synthEntry = ensureSyntheticReport();
                    synthEntry.started += 1;
                    if (rms > synthEntry.peakRms) {
                        synthEntry.peakRms = rms;
                    }
                    if (rms > synthEntry.clipRms) {
                        synthEntry.clipRms = rms;
                        synthEntry.clipSeconds = duration;
                    }
                }
                if (phase === "live") {
                    if (liveContext === null && context) {
                        liveContext = context;
                    }
                    if (!context || context === liveContext) {
                        ensureLiveReport();
                        liveStarts.push(entry);
                    }
                }
                if ((phase === "live" || phase === "live-visibility") && this.buffer && (!liveContext || context === liveContext)) {
                    if (liveContext === null && context) {
                        liveContext = context;
                    }
                    var visItem = {
                        when: scheduled,
                        duration: duration,
                        rms: rms,
                        stopTime: Infinity,
                        disconnectedAt: null,
                        canceled: false,
                        preHide: false,
                        postShow: Boolean(report.visibility && report.visibility.showCount > 0),
                        pushWallMs: nowWallMs(),
                        pushCtxNow: now,
                    };
                    this.__dxVisEntry = visItem;
                    visSources.push(visItem);
                    if (!visActive && visSources.length > visRingLimit) {
                        visSources.shift();
                    }
                    if (phase === "live-visibility" && typeof document !== "undefined" && document.hidden) {
                        ensureVisibilityReport().pushedWhileHidden += 1;
                    }
                }
                // start(0) and start() both request immediate playback; only
                // an explicit time in the past is a late schedule.
                if (typeof when === "number" && when > 0 && context && when < now - 0.005) {
                    report.underruns += 1;
                    if (phase === "live" && (!liveContext || context === liveContext)) {
                        ensureLiveReport().underruns += 1;
                    }
                }
                return result;
            };
        }

        if (sourcePrototype && sourcePrototype.stop) {
            var nativeStop = sourcePrototype.stop;
            sourcePrototype.stop = function (when) {
                var entry = this.__dxAudioEvent;
                var visItem = this.__dxVisEntry;
                var context = this.context;
                var result = nativeStop.apply(this, arguments);
                var stopTime = typeof when === "number" ? when : context ? context.currentTime : 0.0;
                if (visItem && stopTime < visItem.stopTime) {
                    visItem.stopTime = stopTime;
                }
                if (lastDrum && lastDrum.source === this && context) {
                    lastDrum.stopped = (arguments[0] || 0) <= context.currentTime && context.currentTime < entry.when + entry.duration;
                }
                if (entry && !entry.canceled && context && context.currentTime < entry.when && stopTime <= entry.when) {
                    entry.canceled = true;
                    if (visItem) {
                        visItem.canceled = true;
                    }
                    if (entry.phase === "live" && (!liveContext || context === liveContext)) {
                        ensureLiveReport().canceled += 1;
                    }
                }
                return result;
            };
        }

        if (typeof document !== "undefined" && document.addEventListener) {
            document.addEventListener("visibilitychange", function () {
                if (report.phase !== "live-visibility") {
                    return;
                }
                var vis = ensureVisibilityReport();
                var now = liveContext ? liveContext.currentTime : 0.0;
                if (document.hidden) {
                    vis.hideCount += 1;
                    if (vis.hideContextTime < 0.0) {
                        vis.hideContextTime = now;
                    }
                    for (var index = 0; index < visSources.length; ++index) {
                        visSources[index].preHide = true;
                        visSources[index].postShow = false;
                    }
                } else {
                    vis.showCount += 1;
                    vis.showContextTime = now;
                    vis.__showWallMs = nowWallMs();
                }
            });
        }

        if (base && base.createScriptProcessor) {
            var nativeCreateScriptProcessor = base.createScriptProcessor;
            var nativeOnAudioProcess = window.ScriptProcessorNode ? Object.getOwnPropertyDescriptor(ScriptProcessorNode.prototype, "onaudioprocess") : null;
            base.createScriptProcessor = function () {
                var processor = nativeCreateScriptProcessor.apply(this, arguments);
                report.processors += 1;
                var handler = null;
                var listening = false;
                var listenOnce = function () {
                    if (listening) {
                        return;
                    }
                    listening = true;
                    // Registered after the player's own handler, so this
                    // measures the block the player filled, not silence.
                    processor.addEventListener("audioprocess", function (event) {
                        var buffer = event.outputBuffer;
                        if (!buffer) {
                            return;
                        }
                        var rms = bufferRms(buffer);
                        note({
                            kind: "process",
                            phase: report.phase,
                            rms: rms,
                            duration: buffer.duration,
                            channels: buffer.numberOfChannels,
                        });
                        if (report.phase === "synthetic") {
                            var synthProc = ensureSyntheticReport();
                            synthProc.started += 1;
                            if (rms > synthProc.peakRms) {
                                synthProc.peakRms = rms;
                            }
                        }
                        noteRms(rms);
                    });
                };
                Object.defineProperty(processor, "onaudioprocess", {
                    get: function () {
                        return handler;
                    },
                    set: function (value) {
                        handler = value;
                        if (nativeOnAudioProcess && nativeOnAudioProcess.set) {
                            nativeOnAudioProcess.set.call(processor, value);
                        }
                        queueMicrotask(listenOnce);
                    },
                });
                return processor;
            };
        }

        if (window.AudioWorklet && window.AudioWorklet.prototype && window.AudioWorklet.prototype.addModule) {
            var nativeAddModule = window.AudioWorklet.prototype.addModule;
            window.AudioWorklet.prototype.addModule = function () {
                note({ kind: "module", url: String(arguments[0] || "") });
                return nativeAddModule.apply(this, arguments);
            };
        }
        if (window.AudioWorkletNode) {
            var NativeAudioWorkletNode = window.AudioWorkletNode;
            window.AudioWorkletNode = class extends NativeAudioWorkletNode {
                constructor() {
                    super(...arguments);
                    report.worklets += 1;
                    note({ kind: "worklet", name: String(arguments[1] || "") });
                }
            };
        }

        var watchConsole = function (method) {
            if (!console[method]) {
                return false;
            }
            var native = console[method].bind(console);
            console[method] = function () {
                var text = "";
                for (var index = 0; index < arguments.length; ++index) {
                    text += String(arguments[index]) + " ";
                }
                if (text.indexOf("dxaudio-web-smoke") >= 0) {
                    var parsed = parseMarkerJson(text);
                    if (parsed && parsed.event === "phase" && typeof parsed.name === "string") {
                        report.phase = parsed.name;
                        if (parsed.name === "synthetic") {
                            ensureSyntheticReport();
                        }
                        if (parsed.name === "live") {
                            ensureLiveReport();
                        }
                        if (parsed.name === "live-visibility") {
                            visActive = true;
                            ensureVisibilityReport();
                        }
                    } else if (parsed && parsed.event === "played" && parsed.cue === "synthetic") {
                        var synthSummary = ensureSyntheticReport();
                        synthSummary.played = parsed.ok === true;
                        if (typeof parsed.supportsPerBlockDsp === "boolean") {
                            synthSummary.supportsPerBlockDsp = parsed.supportsPerBlockDsp;
                        }
                        if (typeof parsed.warmClips === "number") {
                            synthSummary.warmClips = parsed.warmClips;
                        }
                        if (typeof parsed.expectedRms === "number") {
                            synthSummary.expectedRms = parsed.expectedRms;
                        }
                        if (typeof parsed.expectedSeconds === "number") {
                            synthSummary.expectedSeconds = parsed.expectedSeconds;
                        }
                    } else if (parsed && parsed.event === "live-start") {
                        var liveStart = ensureLiveReport();
                        liveStart.audioThread = parsed.audioThread === true;
                        liveStart.startMs = typeof parsed.startMs === "number" ? parsed.startMs : -1.0;
                        if (liveStart.audioThread) {
                            setTimeout(stallPage, 2400);
                        }
                    } else if (parsed && parsed.event === "live-param-change") {
                        var liveTarget = ensureLiveReport();
                        if (liveContext && liveTarget.paramChangeTime < 0.0) {
                            liveTarget.paramChangeTime = liveContext.currentTime;
                        }
                    } else if (parsed && parsed.event === "live") {
                        var liveSummary = ensureLiveReport();
                        liveSummary.ok = parsed.ok === true;
                        if (typeof parsed.audioThread === "boolean") {
                            liveSummary.audioThread = parsed.audioThread;
                        }
                        if (report.output && heard.context) {
                            report.output.liveEndTime = heard.context.currentTime;
                        }
                        if (typeof parsed.option === "string") {
                            liveSummary.option = parsed.option;
                        }
                        if (typeof parsed.p95CpuMs === "number") {
                            liveSummary.p95CpuMs = parsed.p95CpuMs;
                        }
                        if (typeof parsed.peakCpuMs === "number") {
                            liveSummary.peakCpuMs = parsed.peakCpuMs;
                        }
                        if (typeof parsed.durationSeconds === "number") {
                            liveSummary.durationSeconds = parsed.durationSeconds;
                        }
                        if (typeof parsed.maxLeadMs === "number") {
                            liveSummary.reportedLeadMs = parsed.maxLeadMs;
                        }
                        if (typeof parsed.underruns === "number") {
                            liveSummary.reportedUnderruns = parsed.underruns;
                        }
                        if (typeof parsed.flushes === "number") {
                            liveSummary.reportedFlushes = parsed.flushes;
                        }
                        if (typeof parsed.chunks === "number") {
                            liveSummary.reportedChunks = parsed.chunks;
                        }
                    } else if (parsed && parsed.event === "visibility-ready") {
                        var visReady = ensureVisibilityReport();
                        visReady.ready = true;
                        if (typeof parsed.hideSeconds === "number") {
                            visReady.hideSeconds = parsed.hideSeconds;
                        }
                        if (typeof parsed.underrunsBefore === "number") {
                            visReady.underrunsBefore = parsed.underrunsBefore;
                        }
                    } else if (parsed && parsed.event === "focus-ready") {
                        loseFocus();
                    } else if (parsed && parsed.event === "live-focus" && report.focus) {
                        report.focus.ok = parsed.ok === true;
                        report.focus.underruns = parsed.underruns;
                        report.focus.endTime = heard.context ? heard.context.currentTime : 0.0;
                    } else if (parsed && parsed.event === "live-visibility") {
                        var visSummary = ensureVisibilityReport();
                        visSummary.ok = parsed.ok === true;
                        if (report.output && heard.context) {
                            report.output.visibilityEndTime = heard.context.currentTime;
                        }
                        if (typeof parsed.underrunsAfter === "number") {
                            visSummary.underrunsAfter = parsed.underrunsAfter;
                        }
                    }
                    // The player logs ok:false when Play refuses a cue, so a
                    // marker alone must not count as played.
                    var ok = text.indexOf('"ok":true') >= 0;
                    if (text.indexOf('"cue":"dry"') >= 0) {
                        report.played.dry = ok;
                    }
                    if (text.indexOf('"cue":"shaped"') >= 0) {
                        report.played.shaped = ok;
                    }
                    if (text.indexOf('"event":"done"') >= 0) {
                        finalizeLiveReport();
                        finalizeVisibilityReport();
                        finalizeOutputReport();
                        report.done = true;
                    }
                    note({ kind: "marker", text: text.slice(0, 400) });
                }
                return native.apply(console, arguments);
            };
            return console[method] !== native;
        };
        report.consoleWrapped = watchConsole("log");
        watchConsole("info");

        window.addEventListener("error", function (event) {
            if (report.errors.length < 32) {
                report.errors.push(String(event.message || "unknown error").slice(0, 400));
            }
        });
        report.ready = true;
    };
    try {
        install();
    } catch (error) {
        // The wraps installed before the throw keep working; record the gap.
        if (window.__audioReport && window.__audioReport.errors.length < 32) {
            window.__audioReport.errors.push("shim install: " + String(error).slice(0, 400));
        }
    }
})();
