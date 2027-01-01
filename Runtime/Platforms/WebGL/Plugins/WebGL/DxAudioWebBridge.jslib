var DxAudioWebBridgeLibrary = {
    $DxAudioWebBridge: {
        context: null,
        nextHandle: 1,
        streams: {},
        visibilityInstalled: false,
        isHidden: false,
        visibilityFadeSeconds: 0.05,

        readHidden: function () {
            return typeof document !== "undefined" && Boolean(document.hidden);
        },

        ensureContext: function (sampleRate) {
            if (DxAudioWebBridge.context && DxAudioWebBridge.context.state !== "closed") {
                if (DxAudioWebBridge.context.state === "suspended" && !DxAudioWebBridge.isHidden && !DxAudioWebBridge.readHidden()) {
                    try {
                        var resumeExisting = DxAudioWebBridge.context.resume();
                        if (resumeExisting && typeof resumeExisting.catch === "function") {
                            resumeExisting.catch(function () {});
                        }
                    } catch (error) {}
                }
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
            DxAudioWebBridge.installVisibilityHandler();
            if (ctx.state === "suspended" && !DxAudioWebBridge.isHidden && !DxAudioWebBridge.readHidden()) {
                try {
                    var resumeNew = ctx.resume();
                    if (resumeNew && typeof resumeNew.catch === "function") {
                        resumeNew.catch(function () {});
                    }
                } catch (error) {}
            }
            return ctx;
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
                if (hidden) {
                    for (var hideIndex = 0; hideIndex < keys.length; ++hideIndex) {
                        DxAudioWebBridge.hideStream(DxAudioWebBridge.streams[keys[hideIndex]], now);
                    }
                    return;
                }
                for (var showIndex = 0; showIndex < keys.length; ++showIndex) {
                    DxAudioWebBridge.showStream(DxAudioWebBridge.streams[keys[showIndex]], ctx, now);
                }
                if (ctx.state === "suspended") {
                    try {
                        var resumed = ctx.resume();
                        if (resumed && typeof resumed.catch === "function") {
                            resumed.catch(function () {});
                        }
                    } catch (error) {}
                }
            });
        },

        stopSources: function (list) {
            if (!list) {
                return;
            }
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

        hideStream: function (stream, now) {
            if (!stream) {
                return;
            }
            var visGain = stream.visibilityGainNode.gain;
            // If an earlier fade-out is still running (sub-50 ms tab flicker), keep its ramp intact,
            // drop any newly queued future sources, and cancel any fade-in scheduled after fadeOutEndTime.
            if (stream.fadingSources.length > 0 && now < stream.fadeOutEndTime) {
                DxAudioWebBridge.stopSources(stream.activeSources);
                stream.activeSources = [];
                visGain.cancelScheduledValues(stream.fadeOutEndTime);
                visGain.setValueAtTime(0.0, stream.fadeOutEndTime);
                stream.started = false;
                stream.lastEnd = 0.0;
                stream.needsResume = true;
                stream.pendingFadeIn = true;
                stream.hiddenWallTime = Date.now();
                return;
            }
            var maxFade = DxAudioWebBridge.visibilityFadeSeconds;
            var available = stream.started && stream.lastEnd > now ? stream.lastEnd - now : 0.0;
            var fadeSeconds = available > 0.0 ? Math.min(maxFade, available) : maxFade;
            var fadeEnd = now + fadeSeconds;
            var active = stream.activeSources;
            var hasPlaying = false;
            for (var index = 0; index < active.length; ++index) {
                var item = active[index];
                if (item.startTime >= fadeEnd || item.endTime <= now) {
                    item.source.onended = null;
                    try {
                        item.source.stop();
                    } catch (error) {}
                    try {
                        item.source.disconnect();
                    } catch (error) {}
                } else {
                    hasPlaying = true;
                    stream.fadingSources.push(item);
                    try {
                        item.source.stop(fadeEnd);
                    } catch (error) {}
                }
            }
            stream.activeSources = [];
            stream.started = false;
            stream.lastEnd = 0.0;
            stream.needsResume = true;
            stream.pendingFadeIn = true;
            stream.hiddenWallTime = Date.now();
            if (hasPlaying) {
                DxAudioWebBridge.rampParam(visGain, 0.0, now, fadeSeconds);
                stream.fadeOutEndTime = fadeEnd;
            } else {
                visGain.cancelScheduledValues(now);
                visGain.setValueAtTime(0.0, now);
                stream.fadeOutEndTime = now;
            }
        },

        showStream: function (stream, ctx, now) {
            if (!stream) {
                return;
            }
            DxAudioWebBridge.stopSources(stream.activeSources);
            stream.activeSources = [];
            var elapsedHiddenMs = Date.now() - stream.hiddenWallTime;
            var fadeFinished = ctx.state === "suspended" || now >= stream.fadeOutEndTime || elapsedHiddenMs >= DxAudioWebBridge.visibilityFadeSeconds * 1000.0;
            if (fadeFinished) {
                DxAudioWebBridge.stopSources(stream.fadingSources);
                stream.fadingSources = [];
                stream.fadeOutEndTime = 0.0;
                var visGain = stream.visibilityGainNode.gain;
                visGain.cancelScheduledValues(now);
                visGain.setValueAtTime(0.0, now);
            }
            stream.started = false;
            stream.lastEnd = 0.0;
            stream.totalFramesQueued = 0;
            stream.needsResume = true;
            stream.pendingFadeIn = true;
        },

        stopStreamInternal: function (stream, resetCursor) {
            if (!stream) {
                return;
            }
            DxAudioWebBridge.stopSources(stream.activeSources);
            DxAudioWebBridge.stopSources(stream.fadingSources);
            stream.activeSources = [];
            stream.fadingSources = [];
            stream.started = false;
            stream.lastEnd = 0.0;
            stream.fadeOutEndTime = 0.0;
            if (resetCursor) {
                stream.totalFramesQueued = 0;
            }
            var ctx = DxAudioWebBridge.context;
            var hidden = DxAudioWebBridge.isHidden || DxAudioWebBridge.readHidden();
            if (stream.visibilityGainNode && ctx && ctx.state !== "closed") {
                var visGain = stream.visibilityGainNode.gain;
                visGain.cancelScheduledValues(ctx.currentTime);
                visGain.setValueAtTime(hidden ? 0.0 : 1.0, ctx.currentTime);
            }
            stream.needsResume = hidden;
            stream.pendingFadeIn = hidden;
        },

        rampParam: function (param, target, now, durationSeconds) {
            if (!param) {
                return;
            }
            var duration = durationSeconds > 0.0 ? durationSeconds : 0.005;
            if (typeof param.cancelAndHoldAtTime === "function") {
                param.cancelAndHoldAtTime(now);
            } else {
                var current = param.value;
                param.cancelScheduledValues(now);
                param.setValueAtTime(current, now);
            }
            param.linearRampToValueAtTime(target, now + duration);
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
        var hidden = DxAudioWebBridge.isHidden || DxAudioWebBridge.readHidden();
        var gainNode = ctx.createGain();
        gainNode.gain.value = 1.0;
        var visibilityGainNode = ctx.createGain();
        visibilityGainNode.gain.value = hidden ? 0.0 : 1.0;
        gainNode.connect(visibilityGainNode);
        var pannerNode = typeof ctx.createStereoPanner === "function" ? ctx.createStereoPanner() : null;
        if (pannerNode) {
            pannerNode.pan.value = 0.0;
            visibilityGainNode.connect(pannerNode);
            pannerNode.connect(ctx.destination);
        } else {
            visibilityGainNode.connect(ctx.destination);
        }
        var handle = DxAudioWebBridge.nextHandle++;
        DxAudioWebBridge.streams[handle] = {
            sampleRate: sampleRate,
            channels: channels,
            leadSeconds: clampedLead,
            gainNode: gainNode,
            visibilityGainNode: visibilityGainNode,
            pannerNode: pannerNode,
            started: false,
            lastEnd: 0.0,
            underruns: 0,
            totalFramesQueued: 0,
            activeSources: [],
            fadingSources: [],
            fadeOutEndTime: 0.0,
            hiddenWallTime: hidden ? Date.now() : 0,
            needsResume: hidden,
            pendingFadeIn: hidden,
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
        if (ctx.state === "suspended") {
            try {
                var resumed = ctx.resume();
                if (resumed && typeof resumed.catch === "function") {
                    resumed.catch(function () {});
                }
            } catch (error) {}
        }
        var now = ctx.currentTime;
        var active = stream.activeSources;
        for (var pruneIndex = active.length - 1; pruneIndex >= 0; --pruneIndex) {
            if (active[pruneIndex].endTime + 0.1 < now) {
                try {
                    active[pruneIndex].source.disconnect();
                } catch (error) {}
                active.splice(pruneIndex, 1);
            }
        }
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
        var nextTime = 0.0;
        if (!stream.started) {
            nextTime = now + initialLead;
            if (stream.fadeOutEndTime > nextTime) {
                nextTime = stream.fadeOutEndTime;
            }
            if (stream.pendingFadeIn) {
                stream.pendingFadeIn = false;
                stream.needsResume = false;
                var visGain = stream.visibilityGainNode.gain;
                if (now >= stream.fadeOutEndTime) {
                    visGain.cancelScheduledValues(now);
                    visGain.setValueAtTime(0.0, now);
                }
                visGain.setValueAtTime(0.0, nextTime);
                visGain.linearRampToValueAtTime(1.0, nextTime + DxAudioWebBridge.visibilityFadeSeconds);
            }
            stream.started = true;
        } else if (stream.lastEnd < now) {
            stream.underruns += 1;
            nextTime = now + initialLead;
        } else {
            nextTime = stream.lastEnd;
        }
        var source = ctx.createBufferSource();
        source.buffer = buffer;
        source.connect(stream.gainNode);
        var entry = {
            source: source,
            startTime: nextTime,
            endTime: nextTime + buffer.duration,
            startFrame: stream.totalFramesQueued,
            endFrame: stream.totalFramesQueued + frameCount,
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
        stream.totalFramesQueued = entry.endFrame;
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
        return stream ? stream.underruns : 0;
    },

    DxAudioWebGetContextTime: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed") {
            return -1.0;
        }
        return ctx.currentTime;
    },

    DxAudioWebIsHidden: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (!stream) {
            return 0;
        }
        return DxAudioWebBridge.isHidden || DxAudioWebBridge.readHidden() ? 1 : 0;
    },

    DxAudioWebNeedsResume: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        return stream && stream.needsResume ? 1 : 0;
    },

    DxAudioWebBeginResume: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed") {
            return 0;
        }
        if (DxAudioWebBridge.isHidden || DxAudioWebBridge.readHidden()) {
            return 0;
        }
        var now = ctx.currentTime;
        DxAudioWebBridge.showStream(stream, ctx, now);
        if (ctx.state === "suspended") {
            try {
                var resumed = ctx.resume();
                if (resumed && typeof resumed.catch === "function") {
                    resumed.catch(function () {});
                }
            } catch (error) {}
        }
        stream.needsResume = false;
        return 1;
    },

    DxAudioWebSetVolume: function (handle, volume) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || !(volume === volume)) {
            return 0;
        }
        var clamped = volume < 0.0 ? 0.0 : volume > 1.0 ? 1.0 : volume;
        DxAudioWebBridge.rampParam(stream.gainNode.gain, clamped, ctx.currentTime, 0.005);
        return 1;
    },

    DxAudioWebSetPan: function (handle, pan) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || !stream.pannerNode || !(pan === pan)) {
            return 0;
        }
        var clamped = pan < -1.0 ? -1.0 : pan > 1.0 ? 1.0 : pan;
        DxAudioWebBridge.rampParam(stream.pannerNode.pan, clamped, ctx.currentTime, 0.005);
        return 1;
    },

    DxAudioWebFlushAfter: function (handle, keepSeconds) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed") {
            return -1.0;
        }
        var now = ctx.currentTime;
        var keep = keepSeconds >= 0.008 ? keepSeconds : 0.008;
        var cutoff = now + keep;
        var active = stream.activeSources;
        var kept = [];
        var maxEnd = 0.0;
        var maxFrame = 0;
        var earliestCanceledFrame = null;
        for (var index = 0; index < active.length; ++index) {
            var item = active[index];
            if (item.startTime >= cutoff) {
                if (earliestCanceledFrame === null || item.startFrame < earliestCanceledFrame) {
                    earliestCanceledFrame = item.startFrame;
                }
                item.source.onended = null;
                try {
                    item.source.stop();
                } catch (error) {}
                try {
                    item.source.disconnect();
                } catch (error) {}
            } else if (item.endTime > now) {
                kept.push(item);
                if (item.endTime > maxEnd) {
                    maxEnd = item.endTime;
                    maxFrame = item.endFrame;
                }
            }
        }
        stream.activeSources = kept;
        if (maxEnd > now) {
            stream.lastEnd = maxEnd;
            stream.totalFramesQueued = maxFrame;
        } else {
            stream.started = false;
            stream.lastEnd = 0.0;
            if (earliestCanceledFrame !== null) {
                stream.totalFramesQueued = earliestCanceledFrame;
            }
        }
        return stream.totalFramesQueued;
    },

    DxAudioWebStopStream: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (!stream) {
            return;
        }
        DxAudioWebBridge.stopStreamInternal(stream, true);
    },

    DxAudioWebDestroyStream: function (handle) {
        var stream = DxAudioWebBridge.streams[handle];
        if (!stream) {
            return;
        }
        DxAudioWebBridge.stopStreamInternal(stream, true);
        try {
            stream.gainNode.disconnect();
        } catch (error) {}
        if (stream.visibilityGainNode) {
            try {
                stream.visibilityGainNode.disconnect();
            } catch (error) {}
        }
        if (stream.pannerNode) {
            try {
                stream.pannerNode.disconnect();
            } catch (error) {}
        }
        delete DxAudioWebBridge.streams[handle];
    },
};

autoAddDeps(DxAudioWebBridgeLibrary, "$DxAudioWebBridge");
mergeInto(LibraryManager.library, DxAudioWebBridgeLibrary);
