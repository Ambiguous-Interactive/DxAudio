# DSP float state probe output

Raw output for issue #300 (A17), summarized in
[Float state shapes on Unity's Mono](./dsp-precision.md#float-state-shapes-on-unitys-mono).

## Unity

Output of `dsp-float-state-probe.cs.txt` in dispatch run 47990174778, without timestamps. The 6000.5.2f1 editor ran it
in two projects; the lines below are from the project without the optional integration. The project with it printed
the same hashes, and its timings are inside the ranges in [dsp-precision.md](./dsp-precision.md). The IL2CPP player
lines come next.

```text
shapes, as run: 8 stereo voices, 1024 frames, 64 warmups, 3 rounds of 240 paired passes on Mono 6.13.0 (Visual Studio built mono), 64-bit, Unity 6000.5.2f1 on 13th Gen Intel(R) Core(TM) i9-13900KF, Runtime IL optimized. Stopwatch 10000000 Hz.
agreement, as run, one-pole, locals: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, as run, one-pole, array: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, as run, one-pole, fields: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, as run, stream, no state: float-double difference 0 after 1 block, 0 after 16; block 16 hash float E54BC6596FA60825, double E54BC6596FA60825.
agreement, as run, filter, array: float-double difference 3.353E-08 after 1 block, 8.568E-08 after 16; block 16 hash float 64206CD6468EEB02, double 4050DEBEE8980FEE.
agreement, as run, filter, locals: float-double difference 3.353E-08 after 1 block, 8.568E-08 after 16; block 16 hash float 64206CD6468EEB02, double 4050DEBEE8980FEE.
timing, as run, one-pole, locals, round 1: float p50 41.10 us, double p50 24.40 us, median paired difference -16.60 us (-40.4% of float p50).
timing, as run, one-pole, locals, round 2: float p50 49.60 us, double p50 36.30 us, median paired difference -13.30 us (-26.8% of float p50).
timing, as run, one-pole, locals, round 3: float p50 41.10 us, double p50 24.40 us, median paired difference -16.60 us (-40.4% of float p50).
timing, as run, one-pole, array, round 1: float p50 47.80 us, double p50 25.20 us, median paired difference -22.60 us (-47.3% of float p50).
timing, as run, one-pole, array, round 2: float p50 47.80 us, double p50 25.30 us, median paired difference -22.60 us (-47.3% of float p50).
timing, as run, one-pole, array, round 3: float p50 47.80 us, double p50 25.30 us, median paired difference -22.60 us (-47.3% of float p50).
timing, as run, one-pole, fields, round 1: float p50 41.00 us, double p50 24.60 us, median paired difference -16.40 us (-40.0% of float p50).
timing, as run, one-pole, fields, round 2: float p50 41.00 us, double p50 24.60 us, median paired difference -16.45 us (-40.1% of float p50).
timing, as run, one-pole, fields, round 3: float p50 41.00 us, double p50 24.60 us, median paired difference -16.40 us (-40.0% of float p50).
timing, as run, stream, no state, round 1: float p50 95.45 us, double p50 17.50 us, median paired difference -78.00 us (-81.7% of float p50).
timing, as run, stream, no state, round 2: float p50 95.50 us, double p50 17.50 us, median paired difference -78.00 us (-81.7% of float p50).
timing, as run, stream, no state, round 3: float p50 95.50 us, double p50 17.50 us, median paired difference -78.00 us (-81.7% of float p50).
timing, as run, filter, array, round 1: float p50 140.80 us, double p50 50.10 us, median paired difference -90.80 us (-64.5% of float p50).
timing, as run, filter, array, round 2: float p50 140.90 us, double p50 50.10 us, median paired difference -90.80 us (-64.4% of float p50).
timing, as run, filter, array, round 3: float p50 198.20 us, double p50 84.50 us, median paired difference -113.70 us (-57.4% of float p50).
timing, as run, filter, locals, round 1: float p50 152.50 us, double p50 83.80 us, median paired difference -69.20 us (-45.4% of float p50).
timing, as run, filter, locals, round 2: float p50 152.50 us, double p50 84.00 us, median paired difference -69.10 us (-45.3% of float p50).
timing, as run, filter, locals, round 3: float p50 152.50 us, double p50 84.00 us, median paired difference -69.00 us (-45.2% of float p50).
workloads: 48000 Hz, 1024 frames, 64 warmups, 240 passes on Mono 6.13.0 (Visual Studio built mono), 64-bit, Unity 6000.5.2f1 on 13th Gen Intel(R) Core(TM) i9-13900KF, Runtime IL optimized.
workload, Filter (bursts False), 1 voices: p50 66.00 us, p95 69.60 us.
workload, Filter (bursts False), 8 voices: p50 418.35 us, p95 539.00 us.
workload, Delay (bursts False), 1 voices: p50 14.30 us, p95 14.40 us.
workload, Delay (bursts False), 8 voices: p50 114.70 us, p95 118.10 us.
workload, Distortion (bursts False), 1 voices: p50 15.90 us, p95 19.10 us.
workload, Distortion (bursts False), 8 voices: p50 134.30 us, p95 152.90 us.
workload, Noise Gate (bursts False), 1 voices: p50 8.10 us, p95 8.30 us.
workload, Noise Gate (bursts False), 8 voices: p50 62.85 us, p95 65.10 us.
workload, Noise Gate (bursts True), 8 voices: p50 160.60 us, p95 163.90 us.
workload, Chorus (bursts False), 1 voices: p50 33.95 us, p95 34.00 us.
workload, Chorus (bursts False), 8 voices: p50 271.70 us, p95 275.20 us.
workload, Tremolo (bursts False), 1 voices: p50 6.00 us, p95 6.00 us.
workload, Tremolo (bursts False), 8 voices: p50 48.00 us, p95 48.00 us.
workload, Phaser (bursts False), 1 voices: p50 35.10 us, p95 35.10 us.
workload, Phaser (bursts False), 8 voices: p50 191.80 us, p95 194.40 us.
workload, Phaser (bursts True), 8 voices: p50 192.90 us, p95 195.30 us.
workload, Reverb (bursts False), 1 voices: p50 18.40 us, p95 18.40 us.
workload, Reverb (bursts False), 8 voices: p50 147.10 us, p95 149.10 us.
workload, Reverb (bursts True), 8 voices: p50 212.40 us, p95 216.20 us.
workload, Stereo Width (bursts False), 1 voices: p50 3.10 us, p95 3.10 us.
workload, Stereo Width (bursts False), 8 voices: p50 24.70 us, p95 24.80 us.
shapes, -O=-float32: 8 stereo voices, 1024 frames, 64 warmups, 3 rounds of 240 paired passes on Mono 6.13.0 (Visual Studio built mono), 64-bit, Unity 6000.5.2f1 on 13th Gen Intel(R) Core(TM) i9-13900KF, Runtime IL optimized. Stopwatch 10000000 Hz.
agreement, -O=-float32, one-pole, locals: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, -O=-float32, one-pole, array: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, -O=-float32, one-pole, fields: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, -O=-float32, stream, no state: float-double difference 0 after 1 block, 0 after 16; block 16 hash float E54BC6596FA60825, double E54BC6596FA60825.
agreement, -O=-float32, filter, array: float-double difference 3.353E-08 after 1 block, 8.568E-08 after 16; block 16 hash float 64206CD6468EEB02, double 4050DEBEE8980FEE.
agreement, -O=-float32, filter, locals: float-double difference 3.353E-08 after 1 block, 8.568E-08 after 16; block 16 hash float 64206CD6468EEB02, double 4050DEBEE8980FEE.
timing, -O=-float32, one-pole, locals, round 1: float p50 49.60 us, double p50 36.30 us, median paired difference -13.30 us (-26.8% of float p50).
timing, -O=-float32, one-pole, locals, round 2: float p50 49.60 us, double p50 36.30 us, median paired difference -13.30 us (-26.8% of float p50).
timing, -O=-float32, one-pole, locals, round 3: float p50 49.60 us, double p50 36.30 us, median paired difference -13.30 us (-26.8% of float p50).
timing, -O=-float32, one-pole, array, round 1: float p50 68.70 us, double p50 43.50 us, median paired difference -25.20 us (-36.7% of float p50).
timing, -O=-float32, one-pole, array, round 2: float p50 68.70 us, double p50 43.50 us, median paired difference -25.20 us (-36.7% of float p50).
timing, -O=-float32, one-pole, array, round 3: float p50 68.70 us, double p50 43.50 us, median paired difference -25.10 us (-36.5% of float p50).
timing, -O=-float32, one-pole, fields, round 1: float p50 38.90 us, double p50 23.40 us, median paired difference -15.60 us (-40.1% of float p50).
timing, -O=-float32, one-pole, fields, round 2: float p50 38.90 us, double p50 23.30 us, median paired difference -15.60 us (-40.1% of float p50).
timing, -O=-float32, one-pole, fields, round 3: float p50 49.50 us, double p50 36.30 us, median paired difference -13.30 us (-26.9% of float p50).
timing, -O=-float32, stream, no state, round 1: float p50 91.50 us, double p50 16.90 us, median paired difference -74.65 us (-81.6% of float p50).
timing, -O=-float32, stream, no state, round 2: float p50 125.70 us, double p50 25.90 us, median paired difference -99.80 us (-79.4% of float p50).
timing, -O=-float32, stream, no state, round 3: float p50 125.80 us, double p50 25.90 us, median paired difference -99.90 us (-79.4% of float p50).
timing, -O=-float32, filter, array, round 1: float p50 142.55 us, double p50 50.00 us, median paired difference -91.50 us (-64.2% of float p50).
timing, -O=-float32, filter, array, round 2: float p50 140.80 us, double p50 49.90 us, median paired difference -90.90 us (-64.6% of float p50).
timing, -O=-float32, filter, array, round 3: float p50 133.60 us, double p50 47.40 us, median paired difference -86.20 us (-64.5% of float p50).
timing, -O=-float32, filter, locals, round 1: float p50 106.50 us, double p50 49.80 us, median paired difference -56.70 us (-53.2% of float p50).
timing, -O=-float32, filter, locals, round 2: float p50 106.30 us, double p50 49.80 us, median paired difference -56.50 us (-53.2% of float p50).
timing, -O=-float32, filter, locals, round 3: float p50 106.50 us, double p50 49.80 us, median paired difference -56.70 us (-53.2% of float p50).
shapes, -O=float32: 8 stereo voices, 1024 frames, 64 warmups, 3 rounds of 240 paired passes on Mono 6.13.0 (Visual Studio built mono), 64-bit, Unity 6000.5.2f1 on 13th Gen Intel(R) Core(TM) i9-13900KF, Runtime IL optimized. Stopwatch 10000000 Hz.
agreement, -O=float32, one-pole, locals: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, -O=float32, one-pole, array: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, -O=float32, one-pole, fields: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, -O=float32, stream, no state: float-double difference 0 after 1 block, 0 after 16; block 16 hash float E54BC6596FA60825, double E54BC6596FA60825.
agreement, -O=float32, filter, array: float-double difference 5.239E-08 after 1 block, 5.774E-08 after 16; block 16 hash float BF9649EA54217BD7, double 4050DEBEE8980FEE.
agreement, -O=float32, filter, locals: float-double difference 5.239E-08 after 1 block, 5.774E-08 after 16; block 16 hash float BF9649EA54217BD7, double 4050DEBEE8980FEE.
timing, -O=float32, one-pole, locals, round 1: float p50 22.30 us, double p50 23.90 us, median paired difference 1.60 us (7.2% of float p50).
timing, -O=float32, one-pole, locals, round 2: float p50 22.30 us, double p50 23.90 us, median paired difference 1.60 us (7.2% of float p50).
timing, -O=float32, one-pole, locals, round 3: float p50 21.20 us, double p50 22.80 us, median paired difference 1.60 us (7.5% of float p50).
timing, -O=float32, one-pole, array, round 1: float p50 21.30 us, double p50 21.90 us, median paired difference 0.50 us (2.3% of float p50).
timing, -O=float32, one-pole, array, round 2: float p50 21.30 us, double p50 21.85 us, median paired difference 0.55 us (2.6% of float p50).
timing, -O=float32, one-pole, array, round 3: float p50 39.70 us, double p50 41.60 us, median paired difference 1.90 us (4.8% of float p50).
timing, -O=float32, one-pole, fields, round 1: float p50 36.20 us, double p50 36.20 us, median paired difference 0.10 us (0.3% of float p50).
timing, -O=float32, one-pole, fields, round 2: float p50 23.80 us, double p50 23.90 us, median paired difference 0.20 us (0.8% of float p50).
timing, -O=float32, one-pole, fields, round 3: float p50 23.70 us, double p50 23.90 us, median paired difference 0.20 us (0.8% of float p50).
timing, -O=float32, stream, no state, round 1: float p50 9.70 us, double p50 12.40 us, median paired difference 2.80 us (28.9% of float p50).
timing, -O=float32, stream, no state, round 2: float p50 9.60 us, double p50 12.40 us, median paired difference 2.80 us (29.2% of float p50).
timing, -O=float32, stream, no state, round 3: float p50 9.60 us, double p50 12.40 us, median paired difference 2.80 us (29.2% of float p50).
timing, -O=float32, filter, array, round 1: float p50 46.80 us, double p50 47.00 us, median paired difference 0.20 us (0.4% of float p50).
timing, -O=float32, filter, array, round 2: float p50 82.00 us, double p50 83.70 us, median paired difference 1.70 us (2.1% of float p50).
timing, -O=float32, filter, array, round 3: float p50 46.80 us, double p50 47.00 us, median paired difference 0.20 us (0.4% of float p50).
timing, -O=float32, filter, locals, round 1: float p50 95.30 us, double p50 83.40 us, median paired difference -11.90 us (-12.5% of float p50).
timing, -O=float32, filter, locals, round 2: float p50 95.30 us, double p50 83.40 us, median paired difference -11.90 us (-12.5% of float p50).
timing, -O=float32, filter, locals, round 3: float p50 95.30 us, double p50 83.40 us, median paired difference -11.90 us (-12.5% of float p50).
```

```text
shapes, as run: 8 stereo voices, 1024 frames, 64 warmups, 3 rounds of 240 paired passes on Mono Unity IL2CPP (Dec  7 2026 21:01:50), 64-bit, IL2CPP, Unity 6000.5.2f1 on 13th Gen Intel(R) Core(TM) i9-13900KF, development player, Runtime IL optimized. Stopwatch 10000000 Hz.
agreement, as run, one-pole, locals: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, as run, one-pole, array: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, as run, one-pole, fields: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, as run, stream, no state: float-double difference 0 after 1 block, 0 after 16; block 16 hash float E54BC6596FA60825, double E54BC6596FA60825.
agreement, as run, filter, array: float-double difference 5.239E-08 after 1 block, 5.774E-08 after 16; block 16 hash float BF9649EA54217BD7, double 4050DEBEE8980FEE.
agreement, as run, filter, locals: float-double difference 5.239E-08 after 1 block, 5.774E-08 after 16; block 16 hash float BF9649EA54217BD7, double 4050DEBEE8980FEE.
timing, as run, one-pole, locals, round 1: float p50 12.70 us, double p50 13.10 us, median paired difference 0.40 us (3.1% of float p50).
timing, as run, one-pole, locals, round 2: float p50 12.60 us, double p50 13.10 us, median paired difference 0.40 us (3.2% of float p50).
timing, as run, one-pole, locals, round 3: float p50 12.70 us, double p50 13.10 us, median paired difference 0.40 us (3.1% of float p50).
timing, as run, one-pole, array, round 1: float p50 21.20 us, double p50 21.30 us, median paired difference 0.20 us (0.9% of float p50).
timing, as run, one-pole, array, round 2: float p50 21.20 us, double p50 21.30 us, median paired difference 0.20 us (0.9% of float p50).
timing, as run, one-pole, array, round 3: float p50 21.10 us, double p50 21.30 us, median paired difference 0.20 us (0.9% of float p50).
timing, as run, one-pole, fields, round 1: float p50 34.40 us, double p50 35.10 us, median paired difference 0.60 us (1.7% of float p50).
timing, as run, one-pole, fields, round 2: float p50 34.40 us, double p50 35.10 us, median paired difference 0.70 us (2.0% of float p50).
timing, as run, one-pole, fields, round 3: float p50 34.40 us, double p50 35.10 us, median paired difference 0.70 us (2.0% of float p50).
timing, as run, stream, no state, round 1: float p50 6.65 us, double p50 9.00 us, median paired difference 2.30 us (34.6% of float p50).
timing, as run, stream, no state, round 2: float p50 6.30 us, double p50 8.60 us, median paired difference 2.30 us (36.5% of float p50).
timing, as run, stream, no state, round 3: float p50 6.30 us, double p50 8.60 us, median paired difference 2.30 us (36.5% of float p50).
timing, as run, filter, array, round 1: float p50 28.60 us, double p50 29.30 us, median paired difference 0.80 us (2.8% of float p50).
timing, as run, filter, array, round 2: float p50 28.60 us, double p50 29.40 us, median paired difference 0.80 us (2.8% of float p50).
timing, as run, filter, array, round 3: float p50 28.60 us, double p50 29.30 us, median paired difference 0.70 us (2.4% of float p50).
timing, as run, filter, locals, round 1: float p50 24.35 us, double p50 24.40 us, median paired difference 0.10 us (0.4% of float p50).
timing, as run, filter, locals, round 2: float p50 35.70 us, double p50 35.00 us, median paired difference -0.70 us (-2.0% of float p50).
timing, as run, filter, locals, round 3: float p50 35.70 us, double p50 35.00 us, median paired difference -0.70 us (-2.0% of float p50).
workloads: 48000 Hz, 1024 frames, 64 warmups, 240 passes on Mono Unity IL2CPP (Dec  7 2026 21:01:50), 64-bit, IL2CPP, Unity 6000.5.2f1 on 13th Gen Intel(R) Core(TM) i9-13900KF, development player, Runtime IL optimized.
workload, Filter (bursts False), 1 voices: p50 10.40 us, p95 10.40 us.
workload, Filter (bursts False), 8 voices: p50 83.20 us, p95 84.70 us.
workload, Delay (bursts False), 1 voices: p50 3.65 us, p95 3.80 us.
workload, Delay (bursts False), 8 voices: p50 11.80 us, p95 28.10 us.
workload, Distortion (bursts False), 1 voices: p50 3.30 us, p95 3.40 us.
workload, Distortion (bursts False), 8 voices: p50 26.60 us, p95 27.10 us.
workload, Noise Gate (bursts False), 1 voices: p50 2.40 us, p95 2.60 us.
workload, Noise Gate (bursts False), 8 voices: p50 19.20 us, p95 20.10 us.
workload, Noise Gate (bursts True), 8 voices: p50 20.50 us, p95 21.00 us.
workload, Chorus (bursts False), 1 voices: p50 8.90 us, p95 9.40 us.
workload, Chorus (bursts False), 8 voices: p50 70.70 us, p95 73.00 us.
workload, Tremolo (bursts False), 1 voices: p50 1.40 us, p95 1.50 us.
workload, Tremolo (bursts False), 8 voices: p50 11.50 us, p95 12.00 us.
workload, Phaser (bursts False), 1 voices: p50 3.20 us, p95 3.30 us.
workload, Phaser (bursts False), 8 voices: p50 26.70 us, p95 27.90 us.
workload, Phaser (bursts True), 8 voices: p50 27.15 us, p95 27.90 us.
workload, Reverb (bursts False), 1 voices: p50 2.40 us, p95 2.80 us.
workload, Reverb (bursts False), 8 voices: p50 19.10 us, p95 19.40 us.
workload, Reverb (bursts True), 8 voices: p50 19.10 us, p95 19.40 us.
workload, Stereo Width (bursts False), 1 voices: p50 1.20 us, p95 1.20 us.
workload, Stereo Width (bursts False), 8 voices: p50 8.10 us, p95 8.30 us.
```

## Mono 6.8 proxy

Local proxy on Debian Mono 6.8.0.105, ARM64: the same probe source and `Runtime/Core`, built with Roslyn `-optimize+`,
run with `mono -O=-float32`. The same `mono_jit_parse_options` calls, made through `DllImport("__Internal")`, then
switch the option. Round 3 of each shape is shown. CoreCLR 10.0.15 on the same host rendered the `-O=float32` hashes.

```text
shapes, as run: 8 stereo voices, 1024 frames, 64 warmups, 3 rounds of 240 paired passes on Mono 6.8.0.105 (Debian 6.8.0.105+dfsg-3.3+deb12u1 Sat Jun 21 16:32:42 UTC 2025), 64-bit, Runtime IL optimized. Stopwatch 10000000 Hz.
agreement, as run, one-pole, locals: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, as run, one-pole, array: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, as run, one-pole, fields: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, as run, stream, no state: float-double difference 0 after 1 block, 0 after 16; block 16 hash float E54BC6596FA60825, double E54BC6596FA60825.
agreement, as run, filter, array: float-double difference 3.353E-08 after 1 block, 8.568E-08 after 16; block 16 hash float 64206CD6468EEB02, double 4050DEBEE8980FEE.
agreement, as run, filter, locals: float-double difference 3.353E-08 after 1 block, 8.568E-08 after 16; block 16 hash float 64206CD6468EEB02, double 4050DEBEE8980FEE.
timing, as run, one-pole, locals, round 3: float p50 51.80 us, double p50 39.10 us, median paired difference -12.70 us (-24.5% of float p50).
timing, as run, one-pole, array, round 3: float p50 62.40 us, double p50 47.40 us, median paired difference -15.00 us (-24.0% of float p50).
timing, as run, one-pole, fields, round 3: float p50 52.80 us, double p50 41.75 us, median paired difference -12.90 us (-24.4% of float p50).
timing, as run, stream, no state, round 3: float p50 26.40 us, double p50 24.10 us, median paired difference -2.30 us (-8.7% of float p50).
timing, as run, filter, array, round 3: float p50 131.30 us, double p50 90.70 us, median paired difference -38.10 us (-29.0% of float p50).
timing, as run, filter, locals, round 3: float p50 123.80 us, double p50 86.30 us, median paired difference -37.50 us (-30.3% of float p50).
shapes, -O=-float32: 8 stereo voices, 1024 frames, 64 warmups, 3 rounds of 240 paired passes on Mono 6.8.0.105 (Debian 6.8.0.105+dfsg-3.3+deb12u1 Sat Jun 21 16:32:42 UTC 2025), 64-bit, Runtime IL optimized. Stopwatch 10000000 Hz.
agreement, -O=-float32, one-pole, locals: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, -O=-float32, one-pole, array: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, -O=-float32, one-pole, fields: float-double difference 7.451E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 349ED28C2EEFAB98, double 6C405F7DE3294BF1.
agreement, -O=-float32, stream, no state: float-double difference 0 after 1 block, 0 after 16; block 16 hash float E54BC6596FA60825, double E54BC6596FA60825.
agreement, -O=-float32, filter, array: float-double difference 3.353E-08 after 1 block, 8.568E-08 after 16; block 16 hash float 64206CD6468EEB02, double 4050DEBEE8980FEE.
agreement, -O=-float32, filter, locals: float-double difference 3.353E-08 after 1 block, 8.568E-08 after 16; block 16 hash float 64206CD6468EEB02, double 4050DEBEE8980FEE.
timing, -O=-float32, one-pole, locals, round 3: float p50 60.80 us, double p50 45.90 us, median paired difference -14.80 us (-24.3% of float p50).
timing, -O=-float32, one-pole, array, round 3: float p50 53.20 us, double p50 40.40 us, median paired difference -12.80 us (-24.1% of float p50).
timing, -O=-float32, one-pole, fields, round 3: float p50 51.80 us, double p50 39.10 us, median paired difference -12.70 us (-24.5% of float p50).
timing, -O=-float32, stream, no state, round 3: float p50 22.60 us, double p50 20.50 us, median paired difference -2.10 us (-9.3% of float p50).
timing, -O=-float32, filter, array, round 3: float p50 127.90 us, double p50 90.90 us, median paired difference -38.10 us (-29.8% of float p50).
timing, -O=-float32, filter, locals, round 3: float p50 123.80 us, double p50 86.30 us, median paired difference -37.50 us (-30.3% of float p50).
shapes, -O=float32: 8 stereo voices, 1024 frames, 64 warmups, 3 rounds of 240 paired passes on Mono 6.8.0.105 (Debian 6.8.0.105+dfsg-3.3+deb12u1 Sat Jun 21 16:32:42 UTC 2025), 64-bit, Runtime IL optimized. Stopwatch 10000000 Hz.
agreement, -O=float32, one-pole, locals: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, -O=float32, one-pole, array: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, -O=float32, one-pole, fields: float-double difference 9.313E-09 after 1 block, 7.451E-09 after 16; block 16 hash float 2A6D1B2E18B40DED, double 6C405F7DE3294BF1.
agreement, -O=float32, stream, no state: float-double difference 0 after 1 block, 0 after 16; block 16 hash float E54BC6596FA60825, double E54BC6596FA60825.
agreement, -O=float32, filter, array: float-double difference 5.239E-08 after 1 block, 5.774E-08 after 16; block 16 hash float BF9649EA54217BD7, double 4050DEBEE8980FEE.
agreement, -O=float32, filter, locals: float-double difference 5.239E-08 after 1 block, 5.774E-08 after 16; block 16 hash float BF9649EA54217BD7, double 4050DEBEE8980FEE.
timing, -O=float32, one-pole, locals, round 3: float p50 37.90 us, double p50 38.90 us, median paired difference 1.00 us (2.6% of float p50).
timing, -O=float32, one-pole, array, round 3: float p50 47.00 us, double p50 47.30 us, median paired difference 0.30 us (0.6% of float p50).
timing, -O=float32, one-pole, fields, round 3: float p50 38.50 us, double p50 38.80 us, median paired difference 0.30 us (0.8% of float p50).
timing, -O=float32, stream, no state, round 3: float p50 20.50 us, double p50 22.90 us, median paired difference 2.40 us (11.7% of float p50).
timing, -O=float32, filter, array, round 3: float p50 103.90 us, double p50 103.80 us, median paired difference -0.10 us (-0.1% of float p50).
timing, -O=float32, filter, locals, round 3: float p50 86.40 us, double p50 86.30 us, median paired difference -0.10 us (-0.1% of float p50).
```
