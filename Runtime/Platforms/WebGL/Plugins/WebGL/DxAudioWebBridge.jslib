var DxAudioWebBridgeLibrary = {
    $DxAudioWebBridge: {
        context: null,
        nextHandle: 1,
        streams: {},
        visibilityInstalled: false,

        ensureContext: function (sampleRate) {
            if (DxAudioWebBridge.context && DxAudioWebBridge.context.state !== "closed") {
                if (DxAudioWebBridge.context.state === "suspended") {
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
            if (ctx.state === "suspended") {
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
            document.addEventListener("visibilitychange", function () {
                var ctx = DxAudioWebBridge.context;
                if (!ctx || ctx.state === "closed") {
                    return;
                }
                if (document.hidden) {
                    var keys = Object.keys(DxAudioWebBridge.streams);
                    for (var index = 0; index < keys.length; ++index) {
                        DxAudioWebBridge.stopStreamInternal(DxAudioWebBridge.streams[keys[index]], false);
                    }
                    return;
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

        stopStreamInternal: function (stream, resetCursor) {
            if (!stream) {
                return;
            }
            var active = stream.activeSources;
            for (var index = 0; index < active.length; ++index) {
                var source = active[index].source;
                source.onended = null;
                try {
                    source.stop();
                } catch (error) {}
                try {
                    source.disconnect();
                } catch (error) {}
            }
            stream.activeSources = [];
            stream.started = false;
            stream.lastEnd = 0.0;
            if (resetCursor) {
                stream.totalFramesQueued = 0;
            }
        },

        rampParam: function (param, target, now) {
            if (!param) {
                return;
            }
            if (typeof param.cancelAndHoldAtTime === "function") {
                param.cancelAndHoldAtTime(now);
            } else {
                var current = param.value;
                param.cancelScheduledValues(now);
                param.setValueAtTime(current, now);
            }
            param.linearRampToValueAtTime(target, now + 0.005);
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
        var gainNode = ctx.createGain();
        gainNode.gain.value = 1.0;
        var pannerNode = typeof ctx.createStereoPanner === "function" ? ctx.createStereoPanner() : null;
        if (pannerNode) {
            pannerNode.pan.value = 0.0;
            gainNode.connect(pannerNode);
            pannerNode.connect(ctx.destination);
        } else {
            gainNode.connect(ctx.destination);
        }
        var handle = DxAudioWebBridge.nextHandle++;
        DxAudioWebBridge.streams[handle] = {
            sampleRate: sampleRate,
            channels: channels,
            leadSeconds: clampedLead,
            gainNode: gainNode,
            pannerNode: pannerNode,
            started: false,
            lastEnd: 0.0,
            underruns: 0,
            totalFramesQueued: 0,
            activeSources: [],
        };
        return handle;
    },

    DxAudioWebPushInterleaved: function (handle, floatPtr, frameCount, channels) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || frameCount <= 0 || channels !== stream.channels) {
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
        var now = ctx.currentTime;
        var initialLead = Math.min(stream.leadSeconds * 0.4, 0.03);
        var nextTime = 0.0;
        if (!stream.started) {
            nextTime = now + initialLead;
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
            var index = stream.activeSources.indexOf(entry);
            if (index >= 0) {
                stream.activeSources.splice(index, 1);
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

    DxAudioWebSetVolume: function (handle, volume) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || !(volume === volume)) {
            return 0;
        }
        var clamped = volume < 0.0 ? 0.0 : volume > 1.0 ? 1.0 : volume;
        DxAudioWebBridge.rampParam(stream.gainNode.gain, clamped, ctx.currentTime);
        return 1;
    },

    DxAudioWebSetPan: function (handle, pan) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || !(pan === pan)) {
            return 0;
        }
        var clamped = pan < -1.0 ? -1.0 : pan > 1.0 ? 1.0 : pan;
        if (stream.pannerNode) {
            DxAudioWebBridge.rampParam(stream.pannerNode.pan, clamped, ctx.currentTime);
        }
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
