var DxAudioWebBridgeLibrary = {
    $DxAudioWebBridge: {
        context: null,
        nextHandle: 1,
        streams: {},
        visibilityInstalled: false,
        gestureInstalled: false,
        isHidden: false,
        visibilityFadeSeconds: 0.05,

        // The audio thread can be some milliseconds past currentTime, so a change starts after that.
        scheduleAheadSeconds: 0.01,

        readHidden: function () {
            return typeof document !== "undefined" && Boolean(document.hidden);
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
            try {
                var resumed = ctx.resume();
                if (resumed && typeof resumed.catch === "function") {
                    resumed.catch(function () {});
                }
            } catch (error) {}
        },

        // A browser refuses audio until the first click, touch or key, and a resume() from before it does not count later.
        // The pump stops at its lead while the clock stands still, so no push would ask again.
        installGestureHandler: function () {
            if (DxAudioWebBridge.gestureInstalled || typeof window.addEventListener !== "function") {
                return;
            }
            DxAudioWebBridge.gestureInstalled = true;
            var gestures = ["pointerdown", "pointerup", "mousedown", "touchend", "keydown"];
            for (var index = 0; index < gestures.length; ++index) {
                window.addEventListener(gestures[index], DxAudioWebBridge.resumeContext, true);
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
                if (hidden) {
                    for (var hideIndex = 0; hideIndex < keys.length; ++hideIndex) {
                        DxAudioWebBridge.hideStream(DxAudioWebBridge.streams[keys[hideIndex]], now);
                    }
                    return;
                }
                for (var showIndex = 0; showIndex < keys.length; ++showIndex) {
                    DxAudioWebBridge.showStream(DxAudioWebBridge.streams[keys[showIndex]], ctx, now);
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

        // The next push starts a new queue, and fades in.
        endQueue: function (stream) {
            DxAudioWebBridge.stopSources(stream.activeSources);
            stream.activeSources = [];
            stream.started = false;
            stream.lastEnd = 0.0;
            stream.needsResume = true;
            stream.pendingFadeIn = true;
        },

        hideStream: function (stream, now) {
            stream.hiddenWallTime = Date.now();
            // A tab that hides again within a fade keeps the end of that fade, because its sources stop there.
            if (stream.fadingSources.length === 0 || now >= stream.fadeOutEndTime) {
                var available = stream.started ? stream.lastEnd - now : 0.0;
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
            DxAudioWebBridge.endQueue(stream);
            DxAudioWebBridge.rampTo(stream.visibility, 0.0, now, stream.fadeOutEndTime);
        },

        showStream: function (stream, ctx, now) {
            DxAudioWebBridge.endQueue(stream);
            stream.totalFramesQueued = 0;
            var elapsedHiddenMs = Date.now() - stream.hiddenWallTime;
            if (ctx.state === "suspended" || now >= stream.fadeOutEndTime || elapsedHiddenMs >= DxAudioWebBridge.visibilityFadeSeconds * 1000.0) {
                DxAudioWebBridge.stopSources(stream.fadingSources);
                stream.fadingSources = [];
                stream.fadeOutEndTime = 0.0;
                DxAudioWebBridge.setLevel(stream.visibility, 0.0, now);
            }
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
            if (ctx && ctx.state !== "closed") {
                DxAudioWebBridge.setLevel(stream.visibility, hidden ? 0.0 : 1.0, ctx.currentTime);
            }
            stream.needsResume = hidden;
            stream.pendingFadeIn = hidden;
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
            level.param.cancelScheduledValues(start + 1e-6);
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

        changeLevel: function (stream, level, target, now) {
            if (stream.activeSources.length === 0 && stream.fadingSources.length === 0) {
                DxAudioWebBridge.setLevel(level, target, now);
                return;
            }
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
        var hidden = DxAudioWebBridge.isHidden || DxAudioWebBridge.readHidden();
        var now = ctx.currentTime;
        var gainNode = ctx.createGain();
        var visibilityGainNode = ctx.createGain();
        gainNode.connect(visibilityGainNode);
        var pannerNode = typeof ctx.createStereoPanner === "function" ? ctx.createStereoPanner() : null;
        if (pannerNode) {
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
            volume: DxAudioWebBridge.createLevel(gainNode.gain, 1.0, now),
            visibility: DxAudioWebBridge.createLevel(visibilityGainNode.gain, hidden ? 0.0 : 1.0, now),
            pan: pannerNode ? DxAudioWebBridge.createLevel(pannerNode.pan, 0.0, now) : null,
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
        DxAudioWebBridge.resumeContext();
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
            nextTime = DxAudioWebBridge.onSample(ctx, Math.max(now + initialLead, stream.fadeOutEndTime));
            if (stream.pendingFadeIn) {
                stream.pendingFadeIn = false;
                stream.needsResume = false;
                DxAudioWebBridge.rampBetween(stream.visibility, 1.0, now, nextTime, nextTime + DxAudioWebBridge.visibilityFadeSeconds);
            }
            stream.started = true;
        } else if (stream.lastEnd < now) {
            stream.underruns += 1;
            nextTime = DxAudioWebBridge.onSample(ctx, now + initialLead);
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
        DxAudioWebBridge.resumeContext();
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
        DxAudioWebBridge.changeLevel(stream, stream.volume, clamped, ctx.currentTime);
        return 1;
    },

    DxAudioWebSetPan: function (handle, pan) {
        var stream = DxAudioWebBridge.streams[handle];
        var ctx = DxAudioWebBridge.context;
        if (!stream || !ctx || ctx.state === "closed" || !stream.pan || !(pan === pan)) {
            return 0;
        }
        var clamped = pan < -1.0 ? -1.0 : pan > 1.0 ? 1.0 : pan;
        DxAudioWebBridge.changeLevel(stream, stream.pan, clamped, ctx.currentTime);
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
