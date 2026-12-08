# DSP numeric precision

Issue #185 asks where wider internal state improves DxAudio's rendered signal enough to justify its cost. This page
records the comparison of the production float paths against double-state prototypes. It is a decision record: no
production path changed here. The migration, if any, is a separate change.

## Method

- The probe compiles the shipped `Runtime/Core` sources with `net10.0` and calls the production `AudioMath`,
  `MusicRamp`, `DspFilter`, `DspCompressor`, `DspLimiter` and `SfxThrottle<TKey>` types.
- The double prototypes use the same equations and coefficients with `double` state and cast the output back to
  `float`. The signal input and output fixtures are identical.
- Host: Linux ARM64, .NET 10.0.15, one pinned CPU. The same probe ran three times for the timing rows.
- Filter signal cases use a 0.5 amplitude tone at twice the corner and one million samples. The long-run case uses ten
  million samples at 192 kHz. Envelope cases use 48 kHz.
- Filter CPU uses stereo 1,024-frame blocks, 64 warm-up blocks, and 240 measured blocks. Eight voices run as eight
  independent filters in one loop. Allocation uses the current thread's allocated-byte counter after 256 warm-up
  blocks and 1,000 measured blocks.
- The .NET CPU rows are a proxy. [Unity CPU and allocation](#unity-cpu-and-allocation) has the Unity timing of the
  filter case, from a second probe that runs in the licensed Unity lanes.

The probe source is in [dsp-precision-probe.cs.txt](./dsp-precision-probe.cs.txt), the summarized output used by the
tables is in [dsp-precision-data.md](./dsp-precision-data.md), and the raw run logs are in
`.artifacts/session-097/precision/` (gitignored).

## One-pole state

A one-pole smoother uses the production coefficient. It moves from 0 to 1 for 600 seconds of samples at 48 kHz.

| Time constant | Coefficient   | Float final | Double final | Maximum error | Float stalls      |
| ------------- | ------------- | ----------- | ------------ | ------------- | ----------------- |
| 0.01 s        | 2.08116486e-3 | 0.999985695 | 1.000000000  | 1.431e-5      | yes, after 0.11 s |
| 1 s           | 2.08331167e-5 | 0.998569489 | 1.000000000  | 1.431e-3      | yes, after 6.4 s  |
| 60 s          | 3.47222169e-7 | 0.914169312 | 0.999954600  | 8.579e-2      | yes, after 140 s  |
| 600 s         | 3.47222233e-8 | 0.500000000 | 0.632120577  | 1.321e-1      | yes, after 344 s  |
| 3600 s        | 5.78703707e-9 | 0.125000000 | 0.153518276  | 2.851e-2      | yes, after 457 s  |

A float one-pole state stops moving when its step is below one float ulp. The stopped value is stable, not noisy.
The double state keeps moving. This matters only when a control can use a time constant of many seconds; a 0.01 s
smoother stalls at 0.999986, which is below one sample of audible difference at any normal signal level.

## Music ramps

`MusicRamp` accumulates elapsed time in float and clamps at its duration. The float path reaches its target value
exactly. The table compares the elapsed time when the float path reaches its duration with the double reference
elapsed at that same frame. A negative difference means the float path stopped before the reference reached the
duration. The value error is `|float value - reference value|` at that frame.

| Duration | Frame rate           | Float elapsed at finish | Double elapsed at that frame | Value error at that frame |
| -------- | -------------------- | ----------------------- | ---------------------------- | ------------------------- |
| 60 s     | 30, 60, 144, 1000 Hz | 60.000 s                | 60.000 to 60.022 s           | 0                         |
| 600 s    | 144 Hz               | 600.000 s               | 599.389 s                    | 1.019e-3                  |
| 600 s    | 1000 Hz              | 600.000 s               | 599.472 s                    | 8.800e-4                  |
| 3600 s   | 30 Hz                | 3600.000 s              | 3595.133 s                   | 1.352e-3                  |
| 3600 s   | 1000 Hz              | 3600.000 s              | 3671.471 s                   | 0                         |

A 60 s fade differs by at most 22 ms across the tested frame rates. At 30-144 Hz, a one-hour fade stops at most
4.87 s early, which is 0.14% of its duration. At 1000 Hz the same fade can stop 71.47 s late, or 1.99%. These are
extreme frame rates; the target value is exact. The timing difference is below a perceptual step for a fade and does
not justify double state. Keep `MusicRamp.ElapsedSeconds` in float.

## Recursive filter state

The filter is a topology-preserving state-variable filter. The float output is compared with the same filter using
double integrators and coefficients.

| Rate    | Corner | Quality | Peak dBFS | Maximum error | Error below peak |
| ------- | ------ | ------- | --------- | ------------- | ---------------- |
| 48 kHz  | 40 Hz  | 0.7071  | -13.56    | 6.027e-7      | 110.84 dB        |
| 48 kHz  | 10 Hz  | 20      | -7.57     | 4.776e-5      | 78.85 dB         |
| 96 kHz  | 10 Hz  | 20      | -7.57     | 1.128e-4      | 71.38 dB         |
| 192 kHz | 10 Hz  | 20      | -7.57     | 4.550e-4      | 59.27 dB         |

Every case stayed finite and stable. A ten-million-sample run at 192 kHz, 10 Hz and Q 20 had maximum error
4.550e-4 in the first million samples and 8.747e-6 in the last million, so the error does not grow with time. The
worst error sits about 59 dB below the signal peak. That is close enough to the noise floor of a quiet passage to
matter only when an extreme low corner and high quality are both used at a high sample rate. The normal 40 Hz,
Q 0.707 case is 111 dB below its peak, so float is enough there.

Double state costs 128 extra bytes for eight stereo filters (128 B against 256 B of state), before any double
sample buffer. It does not need a double buffer because the process writes float in place.

## Compressor and limiter envelopes

The compressor keeps its gain in float decibels and the limiter keeps its gain as a float linear value. The release
coefficient comes from `AudioMath.OnePoleCoefficient`, which is already computed in double. The table shows the
float-state error against a double state with the same coefficient, starting at -12 dB.

| Release | Error after 1 s | Error after 60 s |
| ------- | --------------- | ---------------- |
| 0.01 s  | 2.010e-45 dB    | 3.363e-43 dB     |
| 0.1 s   | 3.384e-10 dB    | 3.363e-42 dB     |
| 1 s     | 1.329e-5 dB     | 1.795e-29 dB     |
| 10 s    | 1.484e-4 dB     | 4.490e-5 dB      |
| 60 s    | 1.524e-2 dB     | 5.111e-2 dB      |
| 600 s   | 1.998e-2 dB     | 1.142 dB         |

The table isolates state width from a -12 dB start. The production compressor also starts lower after its attack,
so its absolute gain is not directly comparable; the precision loss is the same state-width effect. A separate
limiter simulation from 0.25 measured 0.335830688 against 0.321371940, a difference of 0.0145. A normal release of
0.1 s or less is exact for any practical purpose. Releases of tens of seconds, which the public setters
currently accept, can stall in float and hold more reduction than the knob says. If long releases are a supported
use, move only those gain fields to double. A clamp on the documented release range is a smaller alternative.

## Rate-limit time

`SfxPlayer` passes `Time.unscaledTime` as a float to `SfxThrottle`. The probe compares that float path with an
integer-step reference at 5 ms resolution. An ideal rate limit accepts once per interval; a late acceptance means
the cue was dropped although its window had opened.

| Session | Interval | Accepted  | Ideal     | Late windows | Longest gap |
| ------- | -------- | --------- | --------- | ------------ | ----------- |
| 1 h     | 0.01 s   | 334,216   | 360,000   | 51,569       | 15 ms       |
| 8 h     | 0.01 s   | 2,127,240 | 2,880,000 | 1,505,520    | 15 ms       |
| 24 h    | 0.01 s   | 6,353,799 | 8,640,000 | 4,405,489    | 20 ms       |
| 72 h    | 0.05 s   | 4,474,734 | 5,184,000 | 4,017,598    | 65 ms       |

The float clock cannot hold a 10 ms window after an hour: about 14% of the ideal windows are late at 1 h and about
52% at 8 h; 26% are missing at 8 h. A separate 72 h run at a 0.5 s interval accepted 518,401 windows against 518,400
ideal, with one window opening 5 ms early. The rate limit is a minimum, so a late window is safe but changes how often
a cue repeats. For rapid footsteps, impacts, or UI clicks this is audible.
The fix is a double time source (`Time.unscaledTimeAsDouble` or `AudioSettings.dspTime`) and a double throttle map.
That is a public time-unit change and must be a separate migration.

## CPU and allocation

Warmed render time for eight independent stereo filters, 1,024 frames, 48 kHz. Values are the range of three
pinned runs.

| Voices | Float p50      | Float p95      | Double p50     | Double p95     |
| ------ | -------------- | -------------- | -------------- | -------------- |
| 1      | 14.9-17.8 us   | 17.4-18.1 us   | 15.0-15.8 us   | 17.3-18.4 us   |
| 8      | 127.9-138.5 us | 151.1-177.8 us | 116.7-127.4 us | 140.9-172.6 us |

Double state is within run noise of float here and measured slightly lower at eight voices. The prototype now uses
independent per-voice input buffers and per-channel state and matches the production control ramp, coefficient
rebuild, and shape switch. Double state is therefore not a CPU reason to avoid a migration. The production float
path measured 0 B across 1,000 warmed eight-voice blocks, so the current render path remains allocation-free. A
double sample buffer would add 16 KiB per 1,024-frame stereo voice (8 KiB float against 16 KiB double); the tested
prototype does not use one.

A second proxy compiled the same subset with `mcs` and ran it on Debian Mono 6.8.0.105, ARM64, one pinned CPU. One
run measured float p50 2,080 us and p95 2,480 us at one voice, and 19,090 us and 26,490 us at eight voices. The
double state measured 2,190/2,570 us and 20,230/24,170 us. Allocation was again 0 B. Repeated runs were noisy: the
eight-voice float p50 ranged from 19,120 to 31,880 us. Mono 6.8 is much slower than the Unity editor runtime and is
not a Unity timing, so it is not used for the decision. The noisier runs do not support a CPU claim either way.

## Unity CPU and allocation

The probe [dsp-precision-unity-probe.cs.txt](./dsp-precision-unity-probe.cs.txt) is an NUnit fixture. It times the
production `DspFilter` against a line-for-line copy with double integrators, ramps and coefficients: low pass 40 Hz,
Q 20, 48 kHz, 1,024-frame stereo blocks. After 64 warm-up passes it runs 3 rounds of 240 passes. Each pass times the
float copy and the double copy back to back, in an order that alternates between passes. "Paired" is the median of
(double - float) per pass, as a share of the float p50; negative means that double is faster. It ran in dispatch run
47947923681 at Unity 6000.5.2f1 and 2021.3.45f1 (both projects, with and without the optional integration) and in a
Windows x64 IL2CPP development player. Every lane compiled the Runtime assembly with IL optimization.

| Runtime                        | CPU        | Voices | Float p50      | Double p50     | Paired          |
| ------------------------------ | ---------- | ------ | -------------- | -------------- | --------------- |
| Unity 6000.5.2f1 editor, Mono  | i7-12700KF | 1      | 79.0 us        | 32.6-32.7 us   | -58.6 to -58.7% |
| Unity 6000.5.2f1 editor, Mono  | i7-12700KF | 8      | 603.2-632.1 us | 247.7-261.5 us | -58.6 to -59.1% |
| Unity 2021.3.45f1 editor, Mono | i9-13900KF | 1      | 49.3-66.0 us   | 12.9-27.1 us   | -58.9 to -74.0% |
| Unity 2021.3.45f1 editor, Mono | i9-13900KF | 8      | 394.2-527.9 us | 103.1-217.4 us | -58.8 to -73.8% |
| Unity 6000.5.2f1 IL2CPP player | i7-12700KF | 1      | 12.1 us        | 12.9 us        | +6.6%           |
| Unity 6000.5.2f1 IL2CPP player | i7-12700KF | 8      | 99.6 us        | 102.9 us       | +3.2 to +3.3%   |

- Both editors report "Mono 6.13.0". There, double state is 2.4 to 3.9 times faster than the shipped float state,
  and the float path is 6.1 to 6.5 times slower than the same path in the IL2CPP player on the same CPU.
- In the IL2CPP player, double state costs 3% to 7%, like CoreCLR.
- No path allocated: 0 `GC.Alloc` samples over 1,000 warm blocks, for float and double, in every lane.
- The largest float-double sample difference is 5.819e-6 in both Unity editors and 2.8e-5 in the IL2CPP player and
  on CoreCLR.
- A local control on upstream Mono 6.8 runs the same loop against the shipped `Runtime/Core`, and changes only its
  `float32` option:
    - With `-O=-float32` (float arithmetic carried in double), the difference is 5.819e-6, as in the Unity editors.
      Float takes 1.36 times the double time.
    - With `float32`, its default, the difference is 2.8e-5, as in IL2CPP and CoreCLR. Float takes 0.90 times the
      double time.
    - Between the two options, the float output itself changes by up to 2.5e-5, and 1 of 2,048 samples is
      bit-identical.
- So the Unity editors' float path matches float arithmetic carried in double. If that is the cause, the editor's
  float output differs from an IL2CPP player's as the two Mono options differ: by up to 2.5e-5 here, about 26 times
  2^-20. That mode reverses the CPU order, but it does not explain the whole gap in Unity.
- [Float DSP state on Unity's Mono](./dsp-float-state.md) shows that the editor itself runs with `float32` off, and that
  the option explains most of the float-double gap. It measured shapes with fixed coefficients. The production
  `DspFilter` did not run under both settings, so the 2.5e-5 above remains a Mono 6.8 measurement.

## Float state shapes on Unity's Mono

[Float DSP state on Unity's Mono](./dsp-float-state.md) times six shapes of float state against double twins in the
Unity editor and an IL2CPP player, for issue [#300](https://github.com/Ambiguous-Interactive/DxAudio/issues/300). The
editor runs Mono with its `float32` option off, and that option explains most of the float-double gap. Every float shape
is slower there, wherever it keeps its state. In the IL2CPP player, double state costs -2.0% to +3.2%.

## Decision

- Move per-sample recursive state to double. This is each value that a render loop carries from one sample to the
  next: filter integrators, one-pole and ramp state, all-pass histories and envelope gains. It also covers the values
  that the loop derives from that state and feeds back, such as a filter's per-frame coefficients. Keep the state in
  double locals within a block and in double fields between blocks. Issue
  [#311](https://github.com/Ambiguous-Interactive/DxAudio/issues/311) completed this migration before the tier test of
  [#191](https://github.com/Ambiguous-Interactive/DxAudio/issues/191) pins its fixtures;
  [dsp-double-state.md](./dsp-double-state.md) records the complete `Runtime/Core` inventory, paired Unity timing,
  editor-player hashes, and the `DspPhaser` exception (kept in float because all tested double variants cost 12% to
  52% under IL2CPP).
    - Editor CPU: these shapes run 1.37 to 2.82 times faster in double in the 6000.5 editor. Mono players may gain the
      same, but they were not measured.
    - IL2CPP CPU: double state costs -2.0% to +3.2% here. The #185 probe's copy of the filter, with its ramps and
      coefficients in double, cost 3% to 7%. The decision accepts this cost. For the one-pole, holding the state in
      locals instead of fields saved far more than that in the player; the filter showed no steady gain.
    - Agreement: with double state, the editor and the player should render the same bits for these paths. The probe
      shows this only for twins that use addition, subtraction and multiplication with fixed coefficients. #311 must
      measure it for the migrated `DspFilter`. If they agree, #191 can hold the editor to the player's bound for these
      paths.
    - Scope: the IL2CPP numbers come from one Windows x64 development player. ARM64 and ARMv7 IL2CPP players were not
      measured, and a fused multiply-add there can change the bits (#191).
    - A path may cost more than 7% under IL2CPP, or still differ between the editor and the player. #311 keeps such a
      path in float, and #191 gives the editor a wider bound for it.
    - The signal benefit within one runtime stays as [measured](#recursive-filter-state): inaudible for normal
      corners and qualities.
- Keep the other per-sample arithmetic in float: math that no recursion feeds back, such as shaping and mixing. A double
  version of the stream shape, which converts each float sample to double and back, costs the IL2CPP player 34.6% to
  36.5%. The editor would run that shape 4.86 to 5.51 times faster, but its editor-player difference does not feed back
  into itself.
- Keep sample buffers and delay and reverb lines in float. Double lines would use twice the memory. A line's feedback
  carries the editor-player difference around the loop, so #191 must name those fixtures as not bit-exact.
- Keep `MusicRamp` and its elapsed time in float. Its target value is exact. At 30-144 Hz a one-hour fade differs by
  at most 0.14%; the 1000 Hz case is 1.99% late. That is below a perceptual step for a fade.
- The compressor and limiter gain state is per-sample recursive state, so #311 moves it to double. When long releases
  are supported, their public time inputs move to double too. At 0.1 s and below the current float state is exact for
  any practical purpose.
- The rate-limit clock uses a double time source and double stored times (issue
  [#189](https://github.com/Ambiguous-Interactive/DxAudio/issues/189)). `SfxPlayer` reads
  `Time.unscaledTimeAsDouble`; the float overloads of `SfxThrottle` remain for callers that hold a float clock. This
  was the clearest audible precision loss in the package.
- Keep double already used for phase, reverb gain exponent computation, and the noise-gate envelope. The
  delay-line gain itself is stored as float. Those paths are not sample-rate state and their extra cost is already
  paid.
