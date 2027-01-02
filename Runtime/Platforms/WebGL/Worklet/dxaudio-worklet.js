/*
    The audio thread's half of a DspLiveVoice in a WebGL player. `dxaudio-worklet.wasm` holds the DSP code of the package, and
    this file is the processor that runs it. Each voice is one node with its own port. All the voices of a page share one
    instance of the module, so only the first one pays for its start.

    The main thread sends `{ number, calls }`, where each call is a name with its arguments. After each message, and when
    something else changes, the processor reports its position, whether a source is active, and the gaps in the sound.
*/
(function () {
    "use strict";

    var VERSION = 1;
    var FADE_SECONDS = 0.05;

    // A gap is a step between the clock of the sound and the clock of the computer. Each window keeps the smallest distance,
    // because a call that is a little late is no gap. The two clocks also drift, but far less than this in one window.
    var CLOCK_WINDOW_SECONDS = 0.5;
    var GAP_MILLISECONDS = 4.0;

    // A browser that starts its output can render some blocks ahead and then wait a second for the device. That is no gap.
    var CLOCK_SETTLE_SECONDS = 0.5;

    // WebKit makes up for lost time after a gap, so there is no step. Its buffer covered 60 ms and not 120 ms.
    var LATE_MILLISECONDS = 100.0;

    // A garbage collector with its usual segments of 16 MB would take 48 MB for a few graphs. The value is hexadecimal.
    var ENVIRONMENT = { DOTNET_GCSegmentSize: "400000" };

    var wasm = null;

    function view() {
        return new DataView(wasm.memory.buffer);
    }

    function copyBytes(bytes, allocate) {
        var pointer = allocate(Math.max(bytes.length, 1));
        new Uint8Array(wasm.memory.buffer, pointer, bytes.length).set(bytes);
        return pointer;
    }

    function asciiBytes(text) {
        return Uint8Array.from(text, function (letter) {
            return letter.charCodeAt(0);
        });
    }

    function writeList(pointer, items, count) {
        view().setUint32(pointer, items, true);
        view().setUint32(pointer + 4, count, true);
    }

    function forHost(bytes) {
        return copyBytes(bytes, function (size) {
            return wasm.cabi_realloc(0, 0, 8, size);
        });
    }

    // The module expects a WASI host. It has no files, no terminal and no secrets, so it gets a clock and nothing else.
    var host = {
        "get-environment": function (result) {
            var names = Object.keys(ENVIRONMENT);
            var table = [];
            names.forEach(function (name) {
                var key = asciiBytes(name);
                var value = asciiBytes(ENVIRONMENT[name]);
                table.push(forHost(key), key.length, forHost(value), value.length);
            });
            writeList(result, forHost(new Uint8Array(Uint32Array.from(table).buffer)), names.length);
        },
        "get-directories": function (result) {
            writeList(result, 0, 0);
        },
        "get-random-bytes": function (count, result) {
            // Only hash tables ask, and they ask again for zeros. Each graph gets its seed from the voice.
            writeList(result, forHost(new Uint8Array(Number(count)).fill(7)), Number(count));
        },
        "wasi:clocks/monotonic-clock/now": function () {
            return BigInt(Date.now()) * BigInt(1000000);
        },
        "wasi:clocks/wall-clock/now": function (result) {
            view().setBigUint64(result, BigInt(0), true);
            view().setUint32(result + 8, 0, true);
        },
    };

    function createImports(module) {
        var imports = {};
        WebAssembly.Module.imports(module).forEach(function (item) {
            var place = item.module.split("@")[0] + "/" + item.name;
            var call = host[place] || host[item.name];
            if (!call) {
                call = function () {
                    if (item.name.indexOf("[resource-drop]") !== 0) {
                        throw new Error("The module called " + place + ".");
                    }
                };
            }
            imports[item.module] = imports[item.module] || {};
            imports[item.module][item.name] = call;
        });
        return imports;
    }

    function startModule(module) {
        if (wasm) {
            return;
        }
        var imports = createImports(module);
        var exports = new WebAssembly.Instance(module, imports).exports;
        wasm = exports;
        try {
            exports._initialize();
            if (exports.dx_version() !== VERSION) {
                throw new Error("The module has version " + exports.dx_version() + ", and the script has version " + VERSION + ".");
            }
        } catch (error) {
            wasm = null;
            throw error;
        }
    }

    function readError() {
        var capacity = 512;
        var pointer = wasm.dx_alloc(capacity);
        var length = wasm.dx_error(pointer, capacity);
        var text = String.fromCharCode.apply(null, new Uint8Array(wasm.memory.buffer, pointer, length));
        wasm.dx_free(pointer);
        return text;
    }

    function withBytes(list, call) {
        var pointers = list.map(function (bytes) {
            return copyBytes(bytes, wasm.dx_alloc);
        });
        // An error here ends the module, so there is nothing to free then.
        var result = call(pointers);
        pointers.forEach(function (pointer) {
            wasm.dx_free(pointer);
        });
        return result;
    }

    class DxAudioVoice extends AudioWorkletProcessor {
        constructor(options) {
            super();
            var settings = options.processorOptions;
            this.channels = settings.channels;
            this.handle = -1;
            this.isClosed = false;
            this.isPlaying = false;
            this.isHeld = false;
            this.level = 1.0;
            this.pass = 0;
            this.received = 0;
            this.wasActive = false;
            this.gaps = 0;
            this.clockStart = CLOCK_SETTLE_SECONDS;
            this.resetClock();
            this.port.onmessage = this.receive.bind(this);
            try {
                startModule(settings.module);
                if (this.open(settings)) {
                    this.report("ready");
                } else {
                    this.isClosed = true;
                    this.port.postMessage({ state: "refused", message: readError() });
                }
            } catch (error) {
                this.fail(error);
            }
        }

        open(settings) {
            this.blockFrames = settings.blockFrames;
            this.handle = withBytes([settings.document], function (pointers) {
                return wasm.dx_open(
                    pointers[0],
                    settings.document.length,
                    sampleRate,
                    settings.channels,
                    settings.blockFrames,
                    settings.seedLow,
                    settings.seedHigh,
                    settings.totalFrames,
                    settings.parameterCapacity,
                );
            });
            if (this.handle < 0) {
                return false;
            }
            this.block = wasm.dx_block(this.handle);
            return true;
        }

        fail(error) {
            this.close();
            this.port.postMessage({ state: "failed", message: String((error && error.message) || error) });
        }

        close() {
            if (0 <= this.handle && wasm) {
                wasm.dx_close(this.handle);
            }
            this.handle = -1;
            this.isClosed = true;
        }

        isMoving() {
            return this.isPlaying && (0.0 < this.level || !this.isHeld);
        }

        report(state) {
            this.wasActive = wasm.dx_active(this.handle) !== 0;
            this.port.postMessage({
                state: state || "position",
                pass: this.pass,
                received: this.received,
                frame: wasm.dx_frame(this.handle),
                time: currentTime,
                isMoving: this.isMoving(),
                isActive: this.wasActive,
                gaps: this.gaps,
            });
        }

        receive(event) {
            if (this.isClosed) {
                return;
            }
            try {
                var calls = event.data.calls;
                var posted = false;
                for (var index = 0; index < calls.length; ++index) {
                    var call = calls[index];
                    if (call[0] === "post") {
                        wasm.dx_post(this.handle, call[1], call[2]);
                        posted = true;
                        continue;
                    }
                    // The changes of one frame go in together, and before what came after them.
                    if (posted && call[0] !== "parameter") {
                        wasm.dx_drain(this.handle);
                        posted = false;
                    }
                    this.call(call);
                }
                if (this.isClosed) {
                    return;
                }
                if (posted) {
                    wasm.dx_drain(this.handle);
                }
                this.received = event.data.number;
                this.report();
            } catch (error) {
                this.fail(error);
            }
        }

        call(call) {
            switch (call[0]) {
                case "parameter":
                    withBytes([call[1], call[2]], (pointers) => wasm.dx_parameter(this.handle, pointers[0], call[1].length, pointers[1], call[2].length));
                    break;
                case "bind":
                    wasm.dx_bind(this.handle, call[1]);
                    break;
                case "expect":
                    wasm.dx_expect(this.handle, call[1]);
                    break;
                case "repeat":
                    wasm.dx_repeat(this.handle, call[1], call[2]);
                    break;
                case "restore":
                    wasm.dx_restore(this.handle, call[1], call[2]);
                    break;
                case "schedule":
                    wasm.dx_schedule(this.handle, call[1], call[2], call[3]);
                    break;
                case "start":
                    // A graph can start its own notes, and it does so with the first block.
                    wasm.dx_expect(this.handle, 0);
                    this.isPlaying = true;
                    this.level = 1.0;
                    this.resetClock();
                    break;
                case "stop":
                    wasm.dx_reset(this.handle);
                    this.isPlaying = false;
                    this.pass = call[1];
                    this.gaps = 0;
                    break;
                case "hold":
                    this.isHeld = true;
                    break;
                case "release":
                    this.isHeld = false;
                    this.resetClock();
                    break;
                case "clock":
                    this.clockStart = currentTime + CLOCK_SETTLE_SECONDS;
                    this.resetClock();
                    break;
                case "close":
                    this.close();
                    break;
                default:
                    throw new Error("Unknown call " + call[0] + ".");
            }
        }

        // The sound stops on purpose when the browser suspends it, so that time must not count.
        resetClock() {
            this.clockEnd = 0.0;
            this.clockLow = Infinity;
            this.clockBase = Infinity;
        }

        watchClock() {
            if (currentTime < this.clockStart) {
                return;
            }
            var distance = Date.now() - currentTime * 1000.0;
            if (LATE_MILLISECONDS < distance - Math.min(this.clockLow, this.clockBase)) {
                this.resetClock();
                ++this.gaps;
                this.report();
            }
            if (distance < this.clockLow) {
                this.clockLow = distance;
            }
            if (this.clockEnd === 0.0) {
                this.clockEnd = currentTime + CLOCK_WINDOW_SECONDS;
            } else if (this.clockEnd <= currentTime) {
                var hasGap = GAP_MILLISECONDS < this.clockLow - this.clockBase;
                this.clockBase = this.clockLow;
                this.clockLow = Infinity;
                this.clockEnd = currentTime + CLOCK_WINDOW_SECONDS;
                if (hasGap) {
                    ++this.gaps;
                    this.report();
                }
            }
        }

        process(inputs, outputs) {
            if (this.isClosed) {
                return false;
            }
            if (!this.isMoving()) {
                return true;
            }
            try {
                this.render(outputs[0]);
            } catch (error) {
                this.fail(error);
                return false;
            }
            return true;
        }

        render(output) {
            this.watchClock();
            var length = output[0].length;
            for (var start = 0; start < length; start += this.blockFrames) {
                var frames = Math.min(this.blockFrames, length - start);
                wasm.dx_render(this.handle, frames);
                if (!this.samples || this.samples.buffer !== wasm.memory.buffer) {
                    // The memory moves when it grows.
                    this.samples = new Float32Array(wasm.memory.buffer, this.block, this.blockFrames * this.channels);
                }
                for (var channel = 0; channel < output.length; ++channel) {
                    var target = output[channel];
                    for (var frame = 0; frame < frames; ++frame) {
                        target[start + frame] = this.samples[frame * this.channels + (channel % this.channels)];
                    }
                }
            }
            if (this.isHeld || this.level < 1.0) {
                this.fade(output, length);
            } else if (this.wasActive !== (wasm.dx_active(this.handle) !== 0)) {
                this.report();
            }
        }

        // A hidden page fades out and then holds the graph, so that it goes on from the same place when the page shows again.
        fade(output, length) {
            var step = (this.isHeld ? -1.0 : 1.0) / (FADE_SECONDS * sampleRate);
            for (var frame = 0; frame < length; ++frame) {
                this.level = Math.min(1.0, Math.max(0.0, this.level + step));
                for (var channel = 0; channel < output.length; ++channel) {
                    output[channel][frame] *= this.level;
                }
            }
            if (!this.isMoving()) {
                this.report();
            }
        }
    }

    registerProcessor("dxaudio-voice", DxAudioVoice);
})();
