# Double-precision DSP state migration

Issue [#311](https://github.com/Ambiguous-Interactive/DxAudio/issues/311) carries out the decision in
[DSP numeric precision](./dsp-precision.md#decision). Per-sample recursive state in `Runtime/Core` moves from `float` to
`double`, kept in `double` locals inside each render block and in `double` fields between blocks, unless a path costs
more than 7% in the Windows x64 IL2CPP player or still differs between the editor and the player.

Seven recursive paths migrated to `double` and match bit-for-bit between the Unity 6000.5.2f1 editor and the Windows x64
IL2CPP player. `DspPhaser` stays `float` because all eight tested `double` variants cost 12.0% to 51.6% at normal clock
in the IL2CPP player (exceeding the 7% cap).

## Inventory of render-loop float state in `Runtime/Core`

### Migrated to `double`

| File                                      | Values moved to `double`                                                                                                                          | Notes                                                                                                                                    |
| ----------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------- |
| `Runtime/Core/AudioMath.cs`               | `OnePoleCoefficientDouble` helper                                                                                                                 | Public `OnePoleCoefficient` delegates to it.                                                                                             |
| `Runtime/Core/Dsp/DspFilter.cs`           | `_targetG`, `_targetK`, `_targetPeakGain`, `_activeG`, `_activeK`, `_activePeakGain`, `_smoothingCoefficient`, `_integratorOne`, `_integratorTwo` | Held in `double` locals in mono and stereo fast paths; targets sync from 32-bit `float` properties on the render/reset path.             |
| `Runtime/Core/Dsp/DspDistortion.cs`       | `_toneCoefficient`, `_activeDrive`, `_activeToneCoefficient`, `_smoothingCoefficient`, `_toneState`                                               | Stateless waveshaping (`ShapeTable`, `ShapeStereoPrefix`) stays `float`; `_toneCoefficient` syncs from 32-bit `_toneHz` on render/reset. |
| `Runtime/Core/Dsp/DspCompressor.cs`       | `_makeupLinear`, `_attackCoefficient`, `_releaseCoefficient`, `_gainDecibels`                                                                     | `_thresholdLinear` and cross-thread `_lastGainDecibels` stay 32-bit `float`; coefficients sync on render/prepare.                        |
| `Runtime/Core/Dsp/DspLimiter.cs`          | `_releaseCoefficient`, `_gain`, `_held`                                                                                                           | Lookahead `_delay` buffer and cross-thread `_lastGain` stay 32-bit `float`; `_releaseCoefficient` syncs on render/prepare.               |
| `Runtime/Core/Dsp/DspNoiseGate.cs`        | `_attackCoefficient`, `_releaseCoefficient`                                                                                                       | `_gain` was already `double`; `_openThreshold` and `_lastGain` stay 32-bit `float`; coefficients sync on render/prepare.                 |
| `Runtime/Core/Dsp/DspSampleHold.cs`       | `_outputValue`, `_slewCoefficient`                                                                                                                | Held in `double` locals during `Process`; latched `_heldValue` stays `float`; `_slewCoefficient` syncs on render/reset.                  |
| `Runtime/Core/NativeLiveAudioRingSink.cs` | `_currentVolume`, `_currentPan`, `RingSegment.SmoothingAlpha`                                                                                     | Stereo fast path folds `volume * pan` in `double`; cross-thread `_targetVolume`/`_targetPan` stay 32-bit `float`.                        |

### Kept `float` with recorded reason

| File                                                                                              | Float state or data                                                                                                                 | Reason to stay `float`                                                                                                                          |
| ------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------- |
| `Runtime/Core/Dsp/DspPhaser.cs`                                                                   | `_lowCoefficient`, `_coefficientSpan`, `_wet`, `SweepState` (`Target`, `Coefficient`, `Step`), `ChannelHistory` (`First`..`Fourth`) | Every tested `double` variant cost 12.0% to 51.6% at normal clock in the IL2CPP player (exceeds 7% cap). `#191` gives the editor a wider bound. |
| `Runtime/Core/Dsp/DspDelay.cs`                                                                    | `_history`, `_feedback`, `_echoLevel`                                                                                               | Delay line buffer; doubling memory and feedback mixing is out of scope. `#191` marks delay fixtures non-bit-exact.                              |
| `Runtime/Core/Dsp/DspReverb.cs`                                                                   | `_history`, `_pending`, `_tails`, `_filters`, `DspRamp`                                                                             | Reverb delay lines, their filters and the wet mix; double lines would double memory. Gain exponent computation is already `double`.             |
| `Runtime/Core/Dsp/DspChorus.cs`                                                                   | `_history`, `_wetMix`, interpolation weights                                                                                        | Chorus delay line and non-recursive linear interpolation; LFO phase and oscillator state are already `double`.                                  |
| `Runtime/Core/Dsp/DspPitchShifter.cs`                                                             | `_line`, `_ratio`, interpolation weights                                                                                            | Delay line and non-recursive triangular crossfade; phase and park blend are already `double`.                                                   |
| `Runtime/Core/Dsp/DspDistortion.cs`                                                               | `ShapeTable` (`Value`, `Delta`), `ShapeStereoPrefix`                                                                                | Stateless linear table interpolation and `Math.Tanh` shaping; no per-sample recursion.                                                          |
| `Runtime/Core/Dsp/DspBitCrusher.cs`                                                               | `_held`, `_step`                                                                                                                    | Non-recursive sample-and-hold quantizer; no arithmetic feedback.                                                                                |
| `Runtime/Core/TruePeakFilter.cs`                                                                  | `_history`, `PhaseZero`..`PhaseThree`, `SpreadWeights`                                                                              | 4x FIR polyphase history and taps; non-recursive convolution.                                                                                   |
| `Runtime/Core/Dsp/DspCompressor.cs`                                                               | `_thresholdLinear`, `_lastGainDecibels`                                                                                             | Non-recursive peak comparison (`_thresholdLinear` in `double` triggers spurious `Log10` at float boundary); 32-bit atomic readout.              |
| `Runtime/Core/Dsp/DspLimiter.cs`                                                                  | `_delay`, `_lastGain`                                                                                                               | Sample lookahead ring buffer and 32-bit atomic readout.                                                                                         |
| `Runtime/Core/Dsp/DspNoiseGate.cs`                                                                | `_openThreshold`, `_lastGain`                                                                                                       | Non-recursive peak threshold and 32-bit atomic readout.                                                                                         |
| `Runtime/Core/Dsp/DspSampleHold.cs`                                                               | `_heldValue`                                                                                                                        | Discrete latched target updated only on clock triggers; recursive slew `_outputValue` is `double`.                                              |
| `Runtime/Core/Dsp/DspTremolo.cs`                                                                  | `_preparedDepth`, `_lastGain`                                                                                                       | Stateless sample scaling and 32-bit readout; LFO phase is already `double`.                                                                     |
| `Runtime/Core/Dsp/DspStereoWidth.cs`                                                              | `_preparedWidth`                                                                                                                    | Stateless mid/side matrix scaling; no recursion.                                                                                                |
| `Runtime/Core/Dsp/DspClock.cs`, `DspStepSequencer.cs`, `DspPick.cs`, `DspParticle.cs`             | `_beat`, `_currentValue`, `_selectedValue`, `_currentFrequencyHz`                                                                   | Discrete event-latched values updated on triggers or hops, not recursive per-sample state.                                                      |
| `Runtime/Core/Dsp/DspGraph.cs`, `DspGraphMeterTap.cs`, `DspGraphSpectrumTap.cs`, `DspRenderer.cs` | Sample buffers, edge buffers, peak-hold `_left`/`_right`, spectrum snapshots                                                        | Audio buffers, control snapshots, and max-scan metering; no recursive feedback.                                                                 |
| `Runtime/Core/ListenerMeterTap.cs`, `LiveAudioPump.cs`, `NativeLiveAudioRingSink.cs`              | `_queue`, `_chunkBuffer`, `Samples`, `_targetVolume`, `_targetPan`                                                                  | Sample transport buffers and 32-bit volatile/atomic cross-thread targets.                                                                       |
| `Runtime/Core/MusicRamp.cs`                                                                       | `_elapsedSeconds`                                                                                                                   | Frame-rate fade timer; target value is exact and timing error is <= 0.14% at 30-144 Hz (kept per `#185`).                                       |
| `Runtime/Core/StereoPeakTap.cs`                                                                   | Packed `_audition` ramp (`start`, `target`, `step`), packed `_pending` peaks                                                        | Editor-only Mix Monitor tap; 64-bit CAS packs two 32-bit `float`s, and the linear gain ramp clamps at target.                                   |

All other `Runtime/Core` synthesis and loudness types (`DspAdEnvelope`, `DspChance`, `DspChorus` LFO, `DspClock._nextTickSample`,
`DspDrift`, `DspDust`, `DspEnvelope`, `DspFmBell`, `DspHiHat`, `DspKarplusString`, `DspKickDrum`, `DspLfo`, `DspNoise`, `DspParticle` SVF,
`DspPitchShifter` phase, `DspPolyBlepOscillator`, `DspResonatorBank`, `DspResonatorFilter`, `DspSnareDrum`, `DspThud`, `DspToneBank`, `DspTremolo` phase,
`LoudnessGate`, `MasterLoudness`) already keep their recursive state in `double`.

## Unity 6000.5.2f1 Editor and IL2CPP timing

Measured in paired alternating passes (8 stereo voices, 1,024 frames, 48 kHz, 64 warm-up passes, 3 rounds of 240 passes)
comparing each migrated production type against a verbatim copy of base commit `d28155d`. Negative means migrated is
faster. Runs `48152190837` (i7-12700KF), `48156614249` (i9-13900KF), `48164205406` (i7-12700KF, final stereo
`NativeLiveAudioRingSink`), and `48168401483` (i7-12700KF, extra `DspPhaser` candidates) all compiled Runtime IL
optimized and passed the IL2CPP allocation suite (`77` cases in `6` fixtures, `0` `GC.Alloc` across warm render paths).

### Migrated paths

| Path                              | 6000.5 editor paired vs `d28155d`               | IL2CPP paired (i7-12700KF)                    | IL2CPP paired (i9-13900KF)   | Decision |
| --------------------------------- | ----------------------------------------------- | --------------------------------------------- | ---------------------------- | -------- |
| `DspFilter` (LP 40 Hz, Q 20)      | -37.8% to -80.2%                                | -28.9% to -29.1%                              | -11.0% to -24.9%             | Migrated |
| `DspDistortion` (Drive 20, 3 kHz) | -8.6% to -8.8%                                  | +1.2% to +1.6%                                | +1.5% to +1.6%               | Migrated |
| `DspCompressor`                   | -12.3% to +1.7%                                 | +4.0% to +4.2%                                | +2.1% to +5.8%               | Migrated |
| `DspLimiter`                      | -16.6% to +6.1%                                 | -0.8% to +4.5%                                | -0.7% to -11.6%              | Migrated |
| `DspNoiseGate` (steady)           | -4.9% to +7.3%                                  | -2.3% to -2.6%                                | -4.9%                        | Migrated |
| `DspNoiseGate` (bursts)           | -24.8% to +36.9%                                | -1.5% to -1.2% (run 4 layout: +56.6%)         | -3.3% to -3.5%               | Migrated |
| `DspSampleHold` (slew 20 ms)      | -6.5% to -36.7%                                 | -29.7% to -29.8%                              | -43.1%                       | Migrated |
| `NativeLiveAudioRingSink`         | -67.5% to -82.3% (pre-stereo: -52.9% to -73.4%) | -10.3% to -12.9% (pre-stereo: +5.3% to +5.7%) | (pre-stereo: +8.7% to +9.3%) | Migrated |

Notes on outliers and cross-thread safety:

- `DspNoiseGate` already used `double _gain` at `d28155d`; moving its two coefficients to `double` ran `-1.2%` to `-4.9%`
  in IL2CPP across runs `48152190837`, `48156614249`, and `48164205406`, while an unrelated probe growth shifted binary
  layout in run `48168401483` (`+56.6%` on bursts with unchanged `DspNoiseGate.cs`; editor runs also regressed `+4.2%`
  to `+7.3%` steady in Project 2 and up to `+36.9%` on bursts across Project 1 and Project 2).
- Public setters on all migrated effects write only 32-bit `float` fields; each effect syncs its `double` targets and
  coefficients on the render/prepare/reset path so 32-bit platforms cannot observe torn 64-bit writes.

In the `DspRenderWorkload` + `DspFilter` benchmark on i9-13900KF (`48156614249`), the 8-voice `Filter` row dropped from
`418.4-419.0 us` (editor) and `83.2 us` (IL2CPP) in [dsp-float-state.md](./dsp-float-state.md) to `77.1-163.6 us`
(editor) and `32.6 us` (IL2CPP). The `Distortion` row ran `117.6-139.4 us` (editor) and `27.0 us` (IL2CPP, vs `26.6 us`
at base).

### `DspPhaser` candidates kept in `float`

`DspPhaser` already holds all eight stereo all-pass histories in locals with `ref float` indexing and 64-frame sweep
batches, so there is no array-indexing overhead left to offset per-frame `float <-> double` conversions and register
pressure in IL2CPP. Eight `double` variants were measured against `d28155d`:

| `DspPhaser` `double` variant | Run / CPU                         | 6000.5 editor paired | IL2CPP paired                                | Exceeds +7% |
| ---------------------------- | --------------------------------- | -------------------- | -------------------------------------------- | ----------- |
| DF-II-T generic interleaved  | `48152190837` / i7-12700KF        | -62.9% to -63.4%     | +13.9% to +14.2%                             | Yes         |
| DF-I generic interleaved     | `48156614249` / i9-13900KF        | -63.9% to -69.9%     | +12.0% to +12.8% (1 slow-clock round: +6.3%) | Yes         |
| DF-II-T stereo interleaved   | `48164205406`, `48168401483` / i7 | -63.0% to -64.1%     | +17.9% to +22.0%                             | Yes         |
| DF-I stereo sequential       | `48168401483` / i7-12700KF        | -57.3% to -58.2%     | +20.5%                                       | Yes         |
| DF-I per-channel chunk       | `48168401483` / i7-12700KF        | -52.7% to -54.1%     | +28.9% to +29.1%                             | Yes         |
| TPT 1-multiply sequential    | `48168401483` / i7-12700KF        | -2.3% to -6.2%       | +47.1% to +51.6%                             | Yes         |
| DF-II-T stereo sequential    | `48168401483` / i7-12700KF        | -55.3% to -56.4%     | +16.5% to +16.7%                             | Yes         |
| DF-II-T per-channel chunk    | `48168401483` / i7-12700KF        | -49.5% to -51.2%     | +35.1%                                       | Yes         |

Because every variant exceeds +7% under IL2CPP at normal clock (even the slow-clock DF-I round 1 kept the same `+3.20 us`
penalty: `50.95 -> 54.20 us`), `DspPhaser` stays `float`. Over 16 blocks at 48 kHz and 5 Hz sweep, `DspPhaser` renders
block-16 hash `814B56B217CFCC11` in the editor and `CB6D3EF5943A8E67` in the IL2CPP player; both sit within `1.51e-6` of
the shared double output (`52FB9D2B0453B4A4`), so their editor-player difference is at most `3.0e-6`. Issue `#191`
should grant the editor a wider bound for `DspPhaser` alongside delay and reverb fixtures.

## Editor-player render-hash parity

Every migrated path rendered the exact same FNV-1a 64-bit hash on block 1 and block 16 in the 6000.5.2f1 editor (Mono
6.13, `float32` off) and in the Windows x64 IL2CPP development player in runs `48156614249`, `48164205406`, and
`48168401483` (run `48152190837` preceded the single-rounding stereo pan-gain fold in `NativeLiveAudioRingSink`):

| Workload                             | Base editor (block 16) | Base IL2CPP (block 16) | Migrated editor == IL2CPP (block 1 / block 16) | Max sample change vs base               |
| ------------------------------------ | ---------------------- | ---------------------- | ---------------------------------------------- | --------------------------------------- |
| `DspFilter` fixed (LP 40 Hz, Q 20)   | `64206CD6468EEB02`     | `C0EC59DC2B272E87`     | `6F68604CC935210D` / `FC2123D42455800C`        | `2.20e-7` (ed) / `1.61e-6` (IL2CPP)     |
| `DspFilter` sweep (Bell 40->2000 Hz) | `857273116B6E8C7C`     | `43B9B286C1EE8EEA`     | `06A86DAA9BB2AFD9` / `8D1AD4734CCC6057`        | `2.06e-5`                               |
| `DspDistortion` settled              | `624270B7498B70F5`     | `7967A5B6966C2DAE`     | `DF0E840EE837D7B8` / `076C4742F1E6D808`        | `7.45e-8` (IL2CPP b1) / `5.96e-8` (b16) |
| `DspDistortion` ramp                 | `19CF512365EA07CB`     | `C2AB2E0EEED3CEC7`     | `9A1D3539145FE986` / `8E0320975D9D9C90`        | `6.05e-6`                               |
| `DspCompressor`                      | `C32DD6EE961D60D2`     | `1F48BE3C7BAAE5D6`     | `B5C3998E1EB23672` / `3BA9A746CAF30469`        | `3.58e-7`                               |
| `DspLimiter` sample                  | `41E5A636E021F732`     | `41E5A636E021F732`     | `49F2FCE5F6E53618` / `41E5A636E021F732`        | `0`                                     |
| `DspLimiter` true-peak               | `499F5351E3BF9AE7`     | `499F5351E3BF9AE7`     | `E8193C5134858390` / `499F5351E3BF9AE7`        | `1.49e-8` (block 1) / `0` (block 16)    |
| `DspNoiseGate`                       | `0CE4799E24DE5DD4`     | `0CE4799E24DE5DD4`     | `869AD60152C383C5` / `0CE4799E24DE5DD4`        | `5.96e-8` (block 1) / `0` (block 16)    |
| `DspSampleHold`                      | `073A8CD1505B6B99`     | `85477F498899A079`     | `28C31CF8DF2EC325` / `93FC1317B2ABE6FF`        | `1.16e-7`                               |
| `NativeLiveAudioRingSink`            | `343D162191B8B6A4`     | `343D162191B8B6A4`     | `702A7533BF484040` / `343D162191B8B6A4`        | `1.49e-7` (block 1) / `0` (block 16)    |

At `d28155d`, `DspFilter`, `DspDistortion`, `DspCompressor`, `DspSampleHold`, and `NativeLiveAudioRingSink` (block 1)
diverged between the editor and the IL2CPP player. After migration, every one matches bit-for-bit on x86-64. Note for
`#191`: stateless `float` helpers (`DspDistortion.ShapeStereoPrefix` and `TruePeakFilter.Interpolate`) can still differ
by 1 ULP near double-rounding boundaries on arbitrary inputs, and ARM64/ARMv7 IL2CPP players may differ by FMA rounding.
