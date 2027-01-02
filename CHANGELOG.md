# Changelog

All notable changes to this package are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and the package uses [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- Stop one sound with `SfxPlayer.Stop` or every play of a cue with `StopCue`, and fade out with them and `StopAll` ([#461](https://github.com/Ambiguous-Interactive/DxAudio/issues/461)).
- Pause one sound with `SfxPlayer.TrySetPaused`, keeping its playhead across audio configuration resets, and read where it is with `TryGetPlaybackTime` ([#461](https://github.com/Ambiguous-Interactive/DxAudio/issues/461), [#597](https://github.com/Ambiguous-Interactive/DxAudio/issues/597)).
- Scale the pitch and speed of every sound with `SfxPlayer.Pitch`, such as for slow motion ([#461](https://github.com/Ambiguous-Interactive/DxAudio/issues/461)).
- Mark a voice that fades out with `SfxVoiceState.isFadingOut`, which a new cue takes before every other busy voice ([#461](https://github.com/Ambiguous-Interactive/DxAudio/issues/461)).
- Set or ramp the volume and pitch, follow a transform, and update low-pass and DSP parameters on any live sound with `SfxPlayer.TrySetVolume`, `TrySetPitch`, `TrySetFollowTarget`, `TrySetLowPass`, `TrySetDspParameter` and `TrySetGraphParameter` ([#462](https://github.com/Ambiguous-Interactive/DxAudio/issues/462), [#594](https://github.com/Ambiguous-Interactive/DxAudio/issues/594)).
- Hear each sound end with `SfxPlayer.VoiceStopped` ([#461](https://github.com/Ambiguous-Interactive/DxAudio/issues/461)).
- Override per-call fade durations, ease curves and start time on `MusicPlayer.Play`, `PlayContext` and `Override` with `MusicPlayOptions`, fade out with `MusicPlayer.Stop(float, MusicEase)`, and scale or ramp music pitch with `MusicPlayer.Pitch` and `SetPitch` ([#465](https://github.com/Ambiguous-Interactive/DxAudio/issues/465)).
- Play an optional non-looping intro clip into a seamless loop with `MusicTrack.IntroClip` and `MusicTrackOptions.WithIntroClip`, keeping crossfades, ducks, mute, pause, pitch and stop continuous across the hand-off ([#466](https://github.com/Ambiguous-Interactive/DxAudio/issues/466)).
- Add the optional `WallstopStudios.DxAudio.Components` assembly with allocation-free `SfxEmitter`, `MusicTriggerZone` and `MusicDuckZone` scene trigger components ([#467](https://github.com/Ambiguous-Interactive/DxAudio/issues/467)).
- Add `DspRenderer.RenderVersion` to `DspAssetBaker` hashes so cached WAVs re-bake once when rendered audio changes ([#580](https://github.com/Ambiguous-Interactive/DxAudio/issues/580)).
- Play `DspLiveVoice` in WebGL builds with the same calls as in a native player, and fade it out and in when the browser tab hides and shows ([#538](https://github.com/Ambiguous-Interactive/DxAudio/issues/538)).
- Render a `DspLiveVoice` with a graph asset on the browser's audio thread in WebGL builds, so that a slow frame does not interrupt it, and read `RendersOnAudioThread` to see where it renders ([#538](https://github.com/Ambiguous-Interactive/DxAudio/issues/538)).

### Changed

- **Breaking:** Use `SfxVoiceHandle` for loops too; it replaces `SfxLoopHandle`, so drop `ToVoiceHandle()` and keep the handle that the player returns, because `voice` and `lease` no longer make one ([#594](https://github.com/Ambiguous-Interactive/DxAudio/issues/594)).
- **Breaking:** Replace `StopLoop` with `Stop`, `TrySetLoopPosition` with `TrySetPosition` and `TrySetLoopGain` with `TrySetVolume`, which each work for a loop and a one-shot ([#594](https://github.com/Ambiguous-Interactive/DxAudio/issues/594)).
- Move a paused or waiting one-shot with `TrySetPosition`, which returned `false` for it ([#594](https://github.com/Ambiguous-Interactive/DxAudio/issues/594)).
- **Breaking:** Stack `MusicPlayer.Override` leases in last-in, first-out order so releasing the top override returns to the previous live override instead of dropping directly to the context ([#465](https://github.com/Ambiguous-Interactive/DxAudio/issues/465)).
- Update `DspLiveVoice` after scripts with the default execution order, so that a change from their `Update` is heard one frame sooner ([#538](https://github.com/Ambiguous-Interactive/DxAudio/issues/538)).

### Fixed

- Release a loop from `TryPlayLooping` after the GameObject of its `SfxPlayer` was inactive, where it stayed silent and still counted toward the loop limit ([#461](https://github.com/Ambiguous-Interactive/DxAudio/issues/461)).
- Hold the fade-in of a driven loop while the player is paused between two passes ([#461](https://github.com/Ambiguous-Interactive/DxAudio/issues/461)).
- Reuse the effects of a sound that has ended when its clip starts at an offset or was moved with `TrySeekFromStart`, instead of preparing more of them ([#461](https://github.com/Ambiguous-Interactive/DxAudio/issues/461)).
- Restore live DSP parameter changes by effect instance across structural chain and graph edits instead of dropping restoration for every channel shape ([#488](https://github.com/Ambiguous-Interactive/DxAudio/issues/488)).
- Preserve live DSP parameter changes across audio device configuration changes in every prepared shape while still restoring authored values on the next assignment ([#474](https://github.com/Ambiguous-Interactive/DxAudio/issues/474)).
- Keep held continuous loops, player-paused sounds and active `MusicPlayer` decks at their playheads after an audio configuration reset instead of leaving them silent ([#597](https://github.com/Ambiguous-Interactive/DxAudio/issues/597)).
- Keep a non-looping `MusicTrack` alive when the game pauses its `AudioSource` directly instead of ending it on the next update ([#596](https://github.com/Ambiguous-Interactive/DxAudio/issues/596)).
- Let modes that leave a `DspResonatorBank` fade smoothly without bow pull or new strikes instead of cutting to zero and clicking ([#587](https://github.com/Ambiguous-Interactive/DxAudio/issues/587)).
- Start a `WebLiveAudioSink` stream on the first click, touch or key when it opened before one, and change its volume and pan without a click ([#538](https://github.com/Ambiguous-Interactive/DxAudio/issues/538)).
- Change the volume and pan of a `WebLiveAudioSink` stream and hide its tab without a click in Firefox, and hide a tab without a click just after the stream starts ([#610](https://github.com/Ambiguous-Interactive/DxAudio/issues/610)).
- Play a `WebLiveAudioSink` stream that gets a flush in each frame, which stayed silent, and give it the level and balance of a native player ([#538](https://github.com/Ambiguous-Interactive/DxAudio/issues/538)).

## [0.9.0] - 2026-12-27

### Added

- Add allocation-free typed equality and hashing to the DxMessaging music and pause messages ([#539](https://github.com/Ambiguous-Interactive/DxAudio/issues/539)).
- Add a `Sine` waveform to `DspPolyBlepOscillator` and its asset for a pure tone with no harmonics and no delay ([#533](https://github.com/Ambiguous-Interactive/DxAudio/issues/533)).
- Add a `DspToneBank` source and a `DspToneBankAsset` that hold up to 64 detuned, slowly drifting sines, saws, squares, triangles or pulses, from the center to a wide stereo sound that also holds up in mono ([#533](https://github.com/Ambiguous-Interactive/DxAudio/issues/533), [#545](https://github.com/Ambiguous-Interactive/DxAudio/issues/545), [#553](https://github.com/Ambiguous-Interactive/DxAudio/issues/553)).
- Add `AudioMeasure.TryMeasureMonoLossDecibels`, and warn on a Studio take card when the channels cancel in mono, which is how Unity plays a cue in 3D ([#553](https://github.com/Ambiguous-Interactive/DxAudio/issues/553)).
- Add `DspStepPattern`, which reads step patterns from text, numbers or `Hits`, compares them by their steps and names a step that is not valid ([#558](https://github.com/Ambiguous-Interactive/DxAudio/issues/558)).
- Add `DspSourceAsset.Problem`, so graph checks, cue bakes, the Studio and JSON exports say why a source asset creates no source, such as the step that is not a number ([#560](https://github.com/Ambiguous-Interactive/DxAudio/issues/560)).
- Read the settings of a chorus, delay, noise gate, phaser, reverb, stereo width or tremolo asset from code, through a property such as `DspReverbAsset.WetLevel` ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- Add `DspParameterAddress`, one value for the node, the key and the chain effect of a graph parameter, and make a graph edge from two nodes or from their names ([#558](https://github.com/Ambiguous-Interactive/DxAudio/issues/558)).
- Set the fade curves of a `MusicDuck` and a `MusicLibrary` from code, through `ApplyEase`, `ReleaseEase`, `FadeInEase` and `FadeOutEase` of their options structs ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- List the accepted names of each enum property under `choices` in the graph JSON specification ([#533](https://github.com/Ambiguous-Interactive/DxAudio/issues/533)).
- List every setting of a source or an effect under `properties` in the graph JSON specification, with its type, default, range and unit ([#546](https://github.com/Ambiguous-Interactive/DxAudio/issues/546)).
- List every key of a graph JSON document under `objects` in the specification, for the document, each kind of node and edge, an effect and a knob, so that a tool can write a complete document from it ([#573](https://github.com/Ambiguous-Interactive/DxAudio/issues/573)).
- Add `DspEnvelope`, which holds its level while a gate stays open and fades when it closes, and `DspControlEnvelope`, which moves a parameter the same way, with a `DspEnvelopeAsset` for both ([#534](https://github.com/Ambiguous-Interactive/DxAudio/issues/534)).
- Add `DspScale`, a named musical scale or your own notes, and a `Scale` for `DspParticle` and its asset, so that random pitches stay in key ([#537](https://github.com/Ambiguous-Interactive/DxAudio/issues/537)).
- Add `HighDecayRatio` and `CrossoverHz` to `DspReverb`, its asset and its graph JSON, so that the highs of a room fade before the lows ([#536](https://github.com/Ambiguous-Interactive/DxAudio/issues/536)).
- Mark a gate parameter with `DspParameterDescriptor.IsGate`, so that a wire also closes it where the signal falls, and a live voice hears a quick close and open and holds it through a device change ([#534](https://github.com/Ambiguous-Interactive/DxAudio/issues/534), [#576](https://github.com/Ambiguous-Interactive/DxAudio/issues/576)).
- Add a `DspResonatorFilter` effect and its asset, which let any sound ring the modes of a glass, a bowl or a bell and change while they ring ([#535](https://github.com/Ambiguous-Interactive/DxAudio/issues/535)).
- Add a bow to `DspResonatorBank`, which makes a glass or a bowl sing while the `gate` is open, with `BowPressure` for its start and brightness and `BowVelocity` for its loudness ([#535](https://github.com/Ambiguous-Interactive/DxAudio/issues/535)).
- Add `CustomRatios` to the assets of `DspResonatorBank` and `DspResonatorFilter`, so that a graph JSON import keeps them ([#535](https://github.com/Ambiguous-Interactive/DxAudio/issues/535)).

### Changed

- Render the saws, squares, triangles and pulses of `DspPolyBlepOscillator` in about half the time, with the same output ([#545](https://github.com/Ambiguous-Interactive/DxAudio/issues/545)).
- **Breaking:** Write the ceiling of a limiter to graph JSON as `ceilingDecibels`, which 0.8.0 refuses; an old `ceiling` still loads, but one under -48 dB becomes -48 dB, where the import into Unity refused it ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- Save the volume and cutoffs that a `MusicDuck` made in code plays, such as a volume of 1 for a `volumeScale` of 5 ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Limit `DspCompressor.ThresholdDecibels` to -60 to 0 dB, the range of `DspCompressorAsset`; a lower threshold becomes -60 dB, also from a graph JSON document ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- Apply a change of `DspReverb.DecaySeconds` or `WetLevel` while the tail plays, also from a wire, a knob or a live voice, not at the next preparation ([#536](https://github.com/Ambiguous-Interactive/DxAudio/issues/536)).
- Keep a `DspReverb` with a `WetLevel` of 0 running, so that a live change can bring in its tail; it skipped all work before, so remove the effect to save that time ([#536](https://github.com/Ambiguous-Interactive/DxAudio/issues/536)).
- Raise the limit of `DspReverb.DecaySeconds` from 3 to 10 seconds; code or graph JSON that asks for more than 3 got 3 before, and now gets a longer tail ([#536](https://github.com/Ambiguous-Interactive/DxAudio/issues/536)).
- Bake each graph or chain that holds a `DspParticleAsset`, a `DspResonatorBankAsset` or a `DspReverbAsset` again once, because they have new fields ([#535](https://github.com/Ambiguous-Interactive/DxAudio/issues/535), [#536](https://github.com/Ambiguous-Interactive/DxAudio/issues/536), [#537](https://github.com/Ambiguous-Interactive/DxAudio/issues/537)).
- Move a `DspQuantizer` pitch that is halfway between two notes to the lower one, also across an octave ([#537](https://github.com/Ambiguous-Interactive/DxAudio/issues/537)).
- List the accepted names when a graph JSON import refuses an enum name ([#544](https://github.com/Ambiguous-Interactive/DxAudio/issues/544)).
- **Breaking:** Refuse a graph JSON document with an unknown key, such as `effect` for `effects`, and name the key and the ones that fit; 0.8.0 dropped it, and also took a `moduleName` that is not text ([#573](https://github.com/Ambiguous-Interactive/DxAudio/issues/573)).

### Removed

- **Breaking:** Remove the loose parameters of `DspFmBellAsset`, `DspParticleAsset`, `DspResonatorBankAsset` and `DspThudAsset` `Create`; pass an options struct instead, as in `DspThudAsset.Create(new DspThudOptions { FrequencyHz = 50f })` ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove the loose parameters of `DspClockAsset`, `DspHiHatAsset`, `DspKickDrumAsset`, `DspSnareDrumAsset` and `DspStepSequencerAsset` `Create`; pass an options struct instead, as in `DspKickDrumAsset.Create(new DspKickDrumOptions { FrequencyHz = 50f })` ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove the loose parameters of `DspAdEnvelopeAsset`, `DspDustAsset`, `DspKarplusStringAsset`, `DspNoiseAsset` and `DspPolyBlepOscillatorAsset` `Create`; pass an options struct instead, as in `DspNoiseAsset.Create(new DspNoiseOptions { Gain = 0.5f })` ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove the loose parameters of `DspChorusAsset`, `DspDelayAsset`, `DspPhaserAsset`, `DspPitchShifterAsset`, `DspReverbAsset`, `DspStereoWidthAsset` and `DspTremoloAsset` `Create`; pass an options struct instead, as in `DspReverbAsset.Create(new DspReverbOptions { WetLevel = 0.4f })` ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove the loose parameters of `DspBitCrusherAsset`, `DspCompressorAsset`, `DspDistortionAsset`, `DspFilterAsset`, `DspLimiterAsset` and `DspNoiseGateAsset` `Create`; pass an options struct instead, as in `DspLimiterAsset.Create(new DspLimiterOptions { CeilingDecibels = -3f })` ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove the loose parameters of `DspChainAsset`, `DspGraphAsset` and `DspVibeAsset` `Create`; pass an options struct instead, as in `DspChainAsset.Create(new(filter, delay))` ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove the loose parameters of `MusicDuck`, `MusicLibrary` and `SfxLibrary` `Create`; pass an options struct instead, as in `SfxLibrary.Create(new(blip, hum) { VoiceCount = 8 })`, and give a duck its holders, as in `MusicDuck.Create(new(MusicDuckHolders.One))` ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove the loose parameters of `new SfxVariant` and `new SfxRenderRecipe`; pass options, as in `new SfxVariant(new(clip) { Context = "wood" })`, write an empty take as `new SfxVariant(new())`, and use null for no recipe ([#570](https://github.com/Ambiguous-Interactive/DxAudio/issues/570)).
- **Breaking:** Remove `SfxVariant.FromRecipe`; write `new SfxVariant(recipe)`, or `new SfxVariant(new(recipe) { StartTimeSeconds = 0.02f })` ([#570](https://github.com/Ambiguous-Interactive/DxAudio/issues/570)).
- **Breaking:** Remove the start time and attenuation parameters of `SfxVariant.FromRecipeVariations`; set them, and now also a context, in its options, as in `FromRecipeVariations(recipe, 4, ranges, new() { Context = "wood" })` ([#570](https://github.com/Ambiguous-Interactive/DxAudio/issues/570)).
- **Breaking:** Remove `DspGraphAsset.CreateSourceGraph`; pass a `DspGraphOptions` with no `InputNode` to `DspGraphAsset.Create` instead ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove `DspLimiter.Ceiling`, a linear gain; set `DspLimiter.CeilingDecibels`, from -48 to 0 dB, instead ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- **Breaking:** Remove `QuantizeSemitones`, `ScaleCount`, `MaximumScaleNotes` and the array form of `TrySetScale` from `DspQuantizer`; pass a `DspScale`, as in `quantizer.TrySetScale(new(0f, 3f, 7f))`, and call `DspScale.Quantize` ([#537](https://github.com/Ambiguous-Interactive/DxAudio/issues/537)).
- **Breaking:** Remove `DspLoopRenderer.CreateDrumPatternModule`; pass a `DspDrumPatternOptions` to `TryCreateDrumPatternModule`, which refuses a pattern that does not repeat evenly in `Bars` instead of making the loop longer ([#558](https://github.com/Ambiguous-Interactive/DxAudio/issues/558)).
- **Breaking:** Remove the separate node, key and effect arguments of the live voice, renderer, `TrySetGraphParameter`, `ForModulation`, `SfxRenderKnob` and `DspExposedKnob`; pass one address, as in `voice.TrySetParameter(new("kick", "gain"), 0.5f)` ([#558](https://github.com/Ambiguous-Interactive/DxAudio/issues/558)).
- **Breaking:** Return one `DspParameterAddress`, not two strings, from `DspLiveParameterChannel.TryReadNext` and `TryGetBoundSlot` ([#558](https://github.com/Ambiguous-Interactive/DxAudio/issues/558)).
- **Breaking:** Remove the slot overloads of `DspLiveVoice.TrySetParameter` and `DspLiveParameterChannel.TryWrite`; call `TrySetBoundParameter` and `TryWriteBound` instead ([#558](https://github.com/Ambiguous-Interactive/DxAudio/issues/558)).
- **Breaking:** Remove `DspRenderer.SetParameter`, `DspRenderer.TryScheduleEvent` and `DspParameterEvent`; call `TrySetParameter` or `TryScheduleParameter` instead ([#558](https://github.com/Ambiguous-Interactive/DxAudio/issues/558)).
- **Breaking:** Remove `DspStepSequencer.TryValidatePattern` and `DspStepSequencerAsset.HasValidPattern`; read `IsValid` of a `DspStepPattern`, the new type of the asset's `Pattern`, where blank text is no longer the default pattern ([#558](https://github.com/Ambiguous-Interactive/DxAudio/issues/558)).

### Fixed

- Crossfade the queued audio that `DspLiveVoice.TrySetParameter` replaces, so that the cut does not click ([#576](https://github.com/Ambiguous-Interactive/DxAudio/issues/576)).
- Let a knob on a module node, or a parameter of a graph JSON document, set the `trigger` of a source such as a drum at each start, so 0 mutes it; it had no effect, so delete the baked WAV of such a graph and bake again ([#575](https://github.com/Ambiguous-Interactive/DxAudio/issues/575)).
- Keep the exact ceiling of a limiter in a graph JSON export and import; some moved by up to 0.000004 dB ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- Show in the Inspector the highest **Lookahead Seconds** of a limiter, 1, and **Gate Pulse Frames** of a step sequencer, 48,000; both took more and played the highest ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- List a problem of a vibe's template graph once, not twice, in `DspVibeAsset.FindProblems` and in the checks of the editor ([#548](https://github.com/Ambiguous-Interactive/DxAudio/issues/548)).
- Report only the source node that fails, not also a missing input node or missing knob targets, when a source asset creates no source ([#560](https://github.com/Ambiguous-Interactive/DxAudio/issues/560)).
- Keep a resonator's `ratioSet` when a graph JSON document lists `customRatios` before it ([#544](https://github.com/Ambiguous-Interactive/DxAudio/issues/544)).
- Keep a setting of a `DspResonatorBank` that another thread changes while a block starts; the bank could play the old value until the next change ([#535](https://github.com/Ambiguous-Interactive/DxAudio/issues/535)).
- Keep every one of the `customRatios` of a resonator in a graph JSON export; it wrote only as many as `modeCount`, so a longer list lost its end ([#535](https://github.com/Ambiguous-Interactive/DxAudio/issues/535)).
- Keep the loudness of a `DspResonatorBank` when its pitch moves while it rings; from 220 to 880 Hz it got 12 dB louder ([#535](https://github.com/Ambiguous-Interactive/DxAudio/issues/535)).

## [0.8.0] - 2026-12-20

### Added

- Add typed equality and allocation-free hashing to `SfxDropCounts`, `SfxVoiceState` and `SfxVariation` ([#518](https://github.com/Ambiguous-Interactive/DxAudio/issues/518)).
- Add `SfxPlayer.TryPlay` and `SfxLoopHandle.ToVoiceHandle` to check, move or seek one playing voice from its starting offset ([#522](https://github.com/Ambiguous-Interactive/DxAudio/issues/522)).
- Add `SfxPlayer.ConsumeTakeDrawOnFollow` to keep seeded take and pitch draws in pairs when a cue follows another cue's take ([#523](https://github.com/Ambiguous-Interactive/DxAudio/issues/523)).
- Add `MusicPlayer.TryUseExternalMix` and `CurrentVoiceGain` to drive the selected track while earlier tracks finish fading ([#521](https://github.com/Ambiguous-Interactive/DxAudio/issues/521)).
- Add `SfxPlayer.TryClearLoopPosition` to return a held spatial loop to flat playback without restarting it ([#526](https://github.com/Ambiguous-Interactive/DxAudio/issues/526)).

### Fixed

- Release device and library event handlers when clearing an `SfxPlayer` library or abandoning a pool build ([#528](https://github.com/Ambiguous-Interactive/DxAudio/issues/528)).
- Release a destroyed cue's rate limit, take history and shuffle bags without interrupting voices or resetting other cues ([#530](https://github.com/Ambiguous-Interactive/DxAudio/issues/530)).

## [0.7.0] - 2026-12-20

### Added

- Add `DspChain.GetEnumerator`, so a `foreach` walks a chain's effects in signal order without allocating ([#487](https://github.com/Ambiguous-Interactive/DxAudio/issues/487)).
- Add `SfxPlayOptions` `VariantIndex` to play one take without disturbing the shuffle bag, and `Chain`, `ChainMode`, `Graph` and `GraphMode` to replace, append to or skip a cue's DSP for one play from the player's warmed pool ([#479](https://github.com/Ambiguous-Interactive/DxAudio/issues/479)).
- Add `SfxPlayOptions` `FollowTarget`, `DelaySeconds`, `StartDspTime`, `FadeInSeconds` and `FadeInEase` to move one play with a transform, start it late or on the DSP clock, or fade it in ([#478](https://github.com/Ambiguous-Interactive/DxAudio/issues/478)).
- Add `SfxPlayOptions` and `AudioPitchMath`, and `SfxPlayer` `Play`, `TryPlayLooping` and `TryPlayDrivenLoop` overloads that take them or a library key, to change one play's level, pitch, place, pan, low-pass, group, priority or context ([#460](https://github.com/Ambiguous-Interactive/DxAudio/issues/460)).
- Add `AudioFilterHost.PlayChain` for one play's extra chain, `TrySet*Parameter` calls on `AudioFilterHost` and `AudioMixBus` that change a setting in every block shape until the stage starts another play or chain, or the audio configuration changes, and `SfxDspOverrideMode` ([#459](https://github.com/Ambiguous-Interactive/DxAudio/issues/459)).
- Add `SfxPlayer.Warm(DspChainAsset, int)` and `SfxPlayer.Warm(DspGraphAsset, int)` to pre-warm pooled DSP slots for dynamic per-playback chains and graphs ([#458](https://github.com/Ambiguous-Interactive/DxAudio/issues/458)).
- Add `SfxCueOptions` and `MusicTrackOptions` value-type builders with fluent `With*` methods, `SfxCue.Create(in SfxCueOptions)`, and `MusicTrack.Create(in MusicTrackOptions)` ([#457](https://github.com/Ambiguous-Interactive/DxAudio/issues/457), [#471](https://github.com/Ambiguous-Interactive/DxAudio/issues/471)).
- Script DxAudio Studio, validation findings, cue, graph, chain, and EQ authoring, audition, and Mix Monitor from code through public editor APIs ([#121](https://github.com/Ambiguous-Interactive/DxAudio/issues/121)).
- Select sound takes by gameplay context on `SfxVariant`, `SfxCue`, and `SfxPlayOptions.Context`, keeping repeat history per group and rate limits per cue with zero warmed allocations ([#441](https://github.com/Ambiguous-Interactive/DxAudio/issues/441), [#499](https://github.com/Ambiguous-Interactive/DxAudio/issues/499)).
- Play the same take on each animation or dialogue signal with `TryPlayDrivenLoop` and `RestartLoop` ([#382](https://github.com/Ambiguous-Interactive/DxAudio/issues/382)).
- Move or fade a held loop with `TrySetLoopPosition` and `TrySetLoopGain`, and check ownership with `IsLoopHeld` ([#381](https://github.com/Ambiguous-Interactive/DxAudio/issues/381)).
- Switch between Tight and Open in the **Drum synthesis** sample to compare the decay of two seeded drum loops ([#335](https://github.com/Ambiguous-Interactive/DxAudio/issues/335)).
- Use DxAudio Studio to search libraries, compare takes with Space and a peak meter, edit variation and 3D falloff, and jump to problems to fix or silence them ([#131](https://github.com/Ambiguous-Interactive/DxAudio/issues/131)).
- Show the DxAudio mark on the six player components in both Unity editor themes ([#326](https://github.com/Ambiguous-Interactive/DxAudio/issues/326)).

### Changed

- Change hash codes for music attenuation, duck and override leases, random stream states, generators and WebGL clip swaps without changing equality, random sequences or bake fingerprints ([#492](https://github.com/Ambiguous-Interactive/DxAudio/issues/492)).
- Give `SfxRenderKnob`, `SfxRenderKnobRange` and 14 public DSP value types, such as `DspKnobValue` and `DspLoopLength`, hash codes that stay the same from run to run ([#490](https://github.com/Ambiguous-Interactive/DxAudio/issues/490), [#491](https://github.com/Ambiguous-Interactive/DxAudio/issues/491)).
- Pool prepared DSP chain and graph slots across `SfxPlayer` voices with a 32-bit lock-free audio-thread busy fence, cutting multi-cue warm-up memory and rebuilding cleanly on device changes ([#458](https://github.com/Ambiguous-Interactive/DxAudio/issues/458)).
- Merge `SfxPlayer` voice-state refresh and lost-hold reclamation into a single pass and cache the `Centred` fallback `AudioListener` with zero warmed play allocations ([#457](https://github.com/Ambiguous-Interactive/DxAudio/issues/457)).
- Grow Mix Monitor loudness history in small batches so long captures keep exact readings without copying every block ([#383](https://github.com/Ambiguous-Interactive/DxAudio/issues/383)).
- Stop checking a cue for eligibility at its first playable take ([#389](https://github.com/Ambiguous-Interactive/DxAudio/issues/389)).
- Recommend streaming in Auto mode at exactly 30 seconds while preserving explicit preferences and existing imports ([#46](https://github.com/Ambiguous-Interactive/DxAudio/issues/46)).
- Move per-sample recursive DSP state in the filter, distortion, dynamics, sample-and-hold, and live ring sink to double precision, improving Unity editor speed and matching IL2CPP output bits with slight changes in rendered output ([#311](https://github.com/Ambiguous-Interactive/DxAudio/issues/311)).

### Removed

- **Breaking:** Remove `MusicTrack.Create(AudioClip, …)` and `MusicTrack.CreateWithGraph`; set the same values on `MusicTrackOptions` instead, as in `MusicTrack.Create(new MusicTrackOptions(clip) { Context = "town", Graph = graph })` ([#503](https://github.com/Ambiguous-Interactive/DxAudio/issues/503)).
- **Breaking:** Remove `SfxCue.Create(IEnumerable<SfxVariant>, …)`, `SfxCue.CreateWithGraph` and `SfxCue.CreateWithVariation`; set the same values on `SfxCueOptions` instead, as in `SfxCue.Create(new SfxCueOptions(takes) { Key = "step", Graph = graph })` ([#503](https://github.com/Ambiguous-Interactive/DxAudio/issues/503)).
- **Breaking:** Make `AudioLoudness`, `AudioMath`, `MusicDuckStack`, `MusicEasing`, `MusicHandOff`, `MusicHandOffKind`, `MusicLoadPolicy`, `MusicOverride`, `MusicRamp`, `SfxRandomMath`, `SfxRandomSeeds`, `SfxSelection` and `SfxVoiceArbiter` internal, so copy any you still use with the helpers they call ([#508](https://github.com/Ambiguous-Interactive/DxAudio/issues/508)).
- **Breaking:** Remove `MusicStopSchedule`, which you can keep by copying the [v0.6.0 class](https://github.com/Ambiguous-Interactive/DxAudio/blob/v0.6.0/Runtime/Core/MusicHandOff.cs#L49-L81) and its `using System` directive into your project ([#509](https://github.com/Ambiguous-Interactive/DxAudio/issues/509)).

### Fixed

- Fill a live voice toward its target lead, up to the per-pump chunk cap, when it starts, recovers from an underrun or flushes, so the frame budget no longer starts it thin enough for one slow frame to gap the audio ([#502](https://github.com/Ambiguous-Interactive/DxAudio/issues/502)).
- Keep audio and modulation wires distinct during DSP graph edits, retaining control settings and rejecting invalid connections ([#410](https://github.com/Ambiguous-Interactive/DxAudio/issues/410)).
- Assign returning drawn-EQ Bell stages in signal order when manual effects move between refits ([#415](https://github.com/Ambiguous-Interactive/DxAudio/issues/415)).
- Clamp malformed serialized filter settings on read so the drawn-EQ preview matches playback ([#418](https://github.com/Ambiguous-Interactive/DxAudio/issues/418)).
- Map graph meters, paired spectra, and selected-node latency through expanded modules and Solo/Bypass without player-build overhead ([#401](https://github.com/Ambiguous-Interactive/DxAudio/issues/401)).
- Discard pre-change samples in `MusicMeterTap` across output device, rate, layout, and continuity transitions until a fresh 1,024-frame window arrives ([#408](https://github.com/Ambiguous-Interactive/DxAudio/issues/408)).
- Read live gain reduction across every active voice, bus, and mix-bus pass of a shared chain while skipping reordered or mutated stages via `DspChainMeter` ([#435](https://github.com/Ambiguous-Interactive/DxAudio/issues/435)).
- Reject non-finite timestamps and intervals in `SfxThrottle` without modifying the previous cue window ([#436](https://github.com/Ambiguous-Interactive/DxAudio/issues/436)).
- Index per-node DSP control wires and skip unchanged trigger frames so wide clock and trigger graphs stay inside the block at high sample rates ([#437](https://github.com/Ambiguous-Interactive/DxAudio/issues/437)).
- Rebuild voice chains, graphs and listener buses when the output device changes during effect setup ([#404](https://github.com/Ambiguous-Interactive/DxAudio/issues/404)).
- Honor the newest effect chain, graph or bus chosen inside an effect factory on voices and the listener ([#405](https://github.com/Ambiguous-Interactive/DxAudio/issues/405)).
- Apply the latest selected music bus to every voice, even when an effect factory changes or destroys the bus ([#396](https://github.com/Ambiguous-Interactive/DxAudio/issues/396)).
- Keep the playing track's gain and playhead when a matching track asset replaces a destroyed one ([#407](https://github.com/Ambiguous-Interactive/DxAudio/issues/407)).
- Index live parameter lookups so large shuffled and reverse-bound control batches drain faster without warmed allocations ([#421](https://github.com/Ambiguous-Interactive/DxAudio/issues/421)).
- Reject scheduled DSP parameter edits inside the in-progress render block, bound same-frame rescheduling, and expose `NextSchedulableFrame` ([#424](https://github.com/Ambiguous-Interactive/DxAudio/issues/424)).
- Refuse graph and module setup inside DSP control callbacks while preserving active buffers ([#425](https://github.com/Ambiguous-Interactive/DxAudio/issues/425)).
- Restore each shared modulation knob once across duplicate effect slots ([#426](https://github.com/Ambiguous-Interactive/DxAudio/issues/426)).
- Keep mute, pan, bound controls and trigger order after a live audio device change, using the latest output rate and channel count ([#411](https://github.com/Ambiguous-Interactive/DxAudio/issues/411)).
- Play the first note when a live voice stops and restarts several times between audio callbacks ([#433](https://github.com/Ambiguous-Interactive/DxAudio/issues/433)).
- Save the first readable value when a DSP trigger becomes a level. Reset restores it after scheduled or direct changes ([#428](https://github.com/Ambiguous-Interactive/DxAudio/issues/428)).
- Stop later scheduled hits when a live voice stops during a callback ([#429](https://github.com/Ambiguous-Interactive/DxAudio/issues/429)).
- Wait for every refused level after reordering effects before firing a shared trigger ([#430](https://github.com/Ambiguous-Interactive/DxAudio/issues/430)).
- Skip scheduled changes to newly added effects until you warm their keys or schedule another change ([#431](https://github.com/Ambiguous-Interactive/DxAudio/issues/431)).
- Live controls keep their graph during callbacks. Modulation follows moved effects. Voices retry failed resets before playback ([#420](https://github.com/Ambiguous-Interactive/DxAudio/issues/420)).
- Rendering keeps its graph, seed and playhead when a callback tries to edit or restart the graph ([#422](https://github.com/Ambiguous-Interactive/DxAudio/issues/422)).
- Apply queued live levels before a hit and limit work when setters post more changes ([#417](https://github.com/Ambiguous-Interactive/DxAudio/issues/417)).
- Prevent a live control update from firing twice when a write overlaps a read ([#414](https://github.com/Ambiguous-Interactive/DxAudio/issues/414)).
- Fit live playback at 176.4 and 192 kHz in the existing buffer and honor a 10 ms lead ([#412](https://github.com/Ambiguous-Interactive/DxAudio/issues/412)).
- Keep the frequency scale Mix Monitor used when it computed each spectrum ([#121](https://github.com/Ambiguous-Interactive/DxAudio/issues/121)).
- Keep a newer music override when an older lease is released ([#397](https://github.com/Ambiguous-Interactive/DxAudio/issues/397)).
- Keep control of tracks started from `Stopped` and preserve paused playheads when a voice is free ([#399](https://github.com/Ambiguous-Interactive/DxAudio/issues/399)).
- Stop fading music on the last fade step even after hours of playback ([#402](https://github.com/Ambiguous-Interactive/DxAudio/issues/402)).
- Keep playing through the current SFX bus when a replacement factory throws ([#398](https://github.com/Ambiguous-Interactive/DxAudio/pull/398)).
- Keep the requested library and its random streams when a custom factory changes the bank during voice setup ([#393](https://github.com/Ambiguous-Interactive/DxAudio/issues/393)).
- Count failed fallback plays without calling the same player's `CueDropped` handlers recursively ([#394](https://github.com/Ambiguous-Interactive/DxAudio/pull/394)).
- Keep the complete 12-byte `SfxLoopHandle` to reject stale and foreign handles after a lease wraps, and rebuild any native layouts that used the old 8-byte handle ([#386](https://github.com/Ambiguous-Interactive/DxAudio/issues/386)).
- Release a lost loop when diagnostics read the voice and stop SFX and music that lost their data just before a pause ([#388](https://github.com/Ambiguous-Interactive/DxAudio/issues/388)).
- Balance new cue takes over complete audio frames so swapping channels preserves the level ([#384](https://github.com/Ambiguous-Interactive/DxAudio/issues/384)).
- Reuse music duck storage so releasing and retaking warmed holds avoids managed allocations ([#380](https://github.com/Ambiguous-Interactive/DxAudio/issues/380)).
- Keep DSP graph ports visible in crowded layouts, separate wires at minimum zoom and click a port to follow each connection ([#377](https://github.com/Ambiguous-Interactive/DxAudio/issues/377)).
- Route DSP graph wires around nodes, use distinct colors at shared ports, keep the selected wire visible at crossings, add **Space Nodes** for crowded layouts and give endpoint names more room in the inspector ([#373](https://github.com/Ambiguous-Interactive/DxAudio/issues/373)).
- Fix manual links in the installed README and Basic usage sample and explain how to import the sample from npm, OpenUPM or a release tarball ([#371](https://github.com/Ambiguous-Interactive/DxAudio/issues/371)).
- Treat non-finite music fades, duck durations and clip offsets as zero so fades finish immediately and playback starts at the beginning ([#309](https://github.com/Ambiguous-Interactive/DxAudio/issues/309)).
- Show how to move an AudioSource off the listener so the mix bus can process the other voices ([#46](https://github.com/Ambiguous-Interactive/DxAudio/issues/46)).
- Respect sequencer rests so a connected drum stays silent when a vibe starts on a rest ([#337](https://github.com/Ambiguous-Interactive/DxAudio/issues/337)).
- Canonicalize NaN bit patterns in `DspBakeHash`, `SfxRandomStream.Fork`, and `UnityHelpersRandomStream.Fork` so fingerprints and forked streams match across CoreCLR, Mono, and IL2CPP; streams forked without a pending Gaussian spare change seeds on x86 CoreCLR/Mono ([#191](https://github.com/Ambiguous-Interactive/DxAudio/issues/191)).
- Guard non-finite random draws in `SfxSelection` and `SfxShuffleBag`, non-finite samples in `DspBitCrusher`, wrap-boundary reads in `DspPitchShifter`, and oversized frame counts in `WebLiveAudioSink.TryFlushAfter` ([#191](https://github.com/Ambiguous-Interactive/DxAudio/issues/191)).
- Give a NaN or infinite `MusicAttenuation` volume or cutoff its open value, so a bad duck no longer stores a NaN that equals silence on some runtimes and not on others ([#299](https://github.com/Ambiguous-Interactive/DxAudio/issues/299)).

## [0.6.0] - 2026-12-06

### Added

- Add a true-peak mode to the limiter (`DspLimiter.TruePeak` and **True Peak** on the limiter asset) that holds the 4x oversampled ITU-R BS.1770 true peak under a dBTP ceiling, and a `TryReadTruePeak` readout ([#202](https://github.com/Ambiguous-Interactive/DxAudio/issues/202)).

### Changed

- Render synthetic clips into the `AudioClip` through one chunk of at most 4,096 frames outside Web players, so a warm clip cache miss no longer allocates a managed copy of the whole clip ([#227](https://github.com/Ambiguous-Interactive/DxAudio/issues/227)).

## [0.5.0] - 2026-12-04

### Added

- Add a single DSP node registry (`DspNodeRegistry`) and versioned `dxaudio-graph` v1 JSON export, import, validation, and spec generation (`DspGraphJson` and `DspGraphJsonEditor`) with named-node refusals ([#237](https://github.com/Ambiguous-Interactive/DxAudio/issues/237)).
- Add an optional Unity Helpers adapter for DxAudio cue selection and reproducible random streams ([#232](https://github.com/Ambiguous-Interactive/DxAudio/issues/232)).
- Add build-time and editor DSP WAV baking (`DspWavWriter`, `DspBakeHash`, `DspClipProcessor`, `DspAssetBaker`, and `DxAudioBakeBuildPreprocessor`) with hash-based skip detection and WebGL clip chain/graph parity ([#230](https://github.com/Ambiguous-Interactive/DxAudio/issues/230)).
- Add live native DSP voices (`DspLiveVoice`, `NativeLiveAudioRingSink`, `DspLiveParameterChannel`, and `DspLiveGraphProducer`) streaming render-ahead blocks through `OnAudioFilterRead` with bounded latest-wins parameter control ([#228](https://github.com/Ambiguous-Interactive/DxAudio/issues/228)).
- Add sample-accurate DSP clock, 16-step sequencer, pitch quantizer, kick/snare/hi-hat drum sources, tail-wrapped loop rendering, and graph loop-length validation ([#225](https://github.com/Ambiguous-Interactive/DxAudio/issues/225)).
- Add DSP vibes (`DspVibeAsset`, `DspVibeGenerator`, and lofi, atmospheric, and dark factory vibes) for constrained knob randomization with acoustic quality gates and quality-diversity selection ([#222](https://github.com/Ambiguous-Interactive/DxAudio/issues/222)).
- Add module editing to the DSP graph canvas with drag and drop, per-instance knobs, breadcrumbs, and commands to encapsulate or unpack nodes ([#132](https://github.com/Ambiguous-Interactive/DxAudio/issues/132)).
- Add reusable DSP graph modules with exposed knobs, per-instance overrides, cycle- and depth-checked flattening, and measured 64-node / 128-edge graph budgets ([#220](https://github.com/Ambiguous-Interactive/DxAudio/issues/220)).
- Add parameter descriptors, port-kind-validated modulation sockets, and drift, LFO, sample-and-hold, chance, and softmax pick control sources for DSP graphs ([#218](https://github.com/Ambiguous-Interactive/DxAudio/issues/218)).
- Add Karplus-Strong string, FM bell, pitch-envelope thud, dust, and particle DSP sources, matching source assets, and per-cue parameter variation ranges for multi-variant synthetic cues ([#216](https://github.com/Ambiguous-Interactive/DxAudio/issues/216)).
- Add warm-up clip synthesis, synthetic cue takes, source-rooted DSP graph assets, an LRU warm clip cache, and Web per-block DSP capability diagnostics ([#214](https://github.com/Ambiguous-Interactive/DxAudio/issues/214)).
- Add an engine-free offline DSP renderer with deterministic per-node seed derivation, resumable block rendering, and sample-accurate parameter events ([#212](https://github.com/Ambiguous-Interactive/DxAudio/issues/212)).
- Add engine-free impact DSP sources (AD envelope, white and pink noise, PolyBLEP oscillator, and modal resonator bank) and allow signal graphs to start from source roots without an external input ([#210](https://github.com/Ambiguous-Interactive/DxAudio/issues/210)).
- Add an engine-free acoustic measurement kit for level, crest, spectral shape, alias floor, T60 decay, pitch, attack time, and loop-seam continuity ([#208](https://github.com/Ambiguous-Interactive/DxAudio/issues/208)).
- Add a budgeted live audio pump and a WebGL Web Audio bridge for gapless, low-latency live synthesis and control on Web builds ([#204](https://github.com/Ambiguous-Interactive/DxAudio/issues/204)).
- Add engine-free random streams with per-node seed derivation, draw discipline, and allocation-free uniform, exponential, and Gaussian draws for composable synthesis ([#196](https://github.com/Ambiguous-Interactive/DxAudio/issues/196)).
- Add a Play Mode Mix Monitor to inspect SFX voice history and clip details, and filter drop markers ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show music deck fades and applied duck gain in the Mix Monitor timeline ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show overlapping music duck holds and their releases in the Mix Monitor timeline ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show SFX waveforms at their recorded playback positions in the Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Mark SFX clips cut short by voice stealing with a red edge in the Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show live stereo sample peaks with peak hold for the listener bus in the Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show estimated master true peaks in dBTP in the Mix Monitor, including peaks between samples ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show short-term and integrated master loudness in LUFS on the Mix Monitor listener bus ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show the listener inserts and add a Master audition fader and mute in Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Add separate audition faders, mute, and solo for selected SFX and Music players in Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show the SFX and Music bus inserts in signal order in Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Show stereo peaks with peak hold for SFX and Music and a Music spectrum in Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Add timeline follow, paused history loops, time and voice counts, and JSON export to Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Measure managed Play() allocations and DxAudio DSP processing time in Mix Monitor ([#133](https://github.com/Ambiguous-Interactive/DxAudio/issues/133)).
- Navigate Signal Graph with a minimap and check its node, edge, buffer, and validation status ([#132](https://github.com/Ambiguous-Interactive/DxAudio/issues/132)).
- Compare a selected Signal Graph node’s input and output spectrum during wet audition ([#132](https://github.com/Ambiguous-Interactive/DxAudio/issues/132)).
- Show stereo node peaks, clip lights, and live edge levels during Signal Graph audition ([#132](https://github.com/Ambiguous-Interactive/DxAudio/issues/132)).
- Solo a node in Signal Graph audition to hear only the paths through it ([#132](https://github.com/Ambiguous-Interactive/DxAudio/issues/132)).
- Bypass individual node effects during graph audition without saving the change to the graph asset ([#132](https://github.com/Ambiguous-Interactive/DxAudio/issues/132)).
- Add DxAudio Problems with named validation rules, project severities, and shared or personal silences ([#135](https://github.com/Ambiguous-Interactive/DxAudio/issues/135)).
- Add a Stereo Width effect for DSP chains and graphs to narrow or widen stereo signals ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add a room Reverb effect for DSP chains and graphs with adjustable decay, wet level, and low CPU cost across several voices ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add a Phaser effect for DSP chains and graphs with adjustable sweep rate, depth, and low CPU cost across several voices ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add a Tremolo effect for DSP chains and graphs with adjustable rate and depth ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add a Chorus effect for DSP chains and graphs to widen sounds with adjustable rate, depth, and mix at low CPU cost across several voices ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add a Noise Gate for DSP chains and graphs to fade quiet tails while keeping stereo channels linked ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add a Delay effect for DSP chains and graphs, with adjustable repeat spacing, feedback, and echo level ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add independent sound and music volume settings that scale voices during playback ([#116](https://github.com/Ambiguous-Interactive/DxAudio/issues/116)).

### Changed

- Apply a shared dark and light theme to the authoring selection, DSP graph, and drawn EQ ([#130](https://github.com/Ambiguous-Interactive/DxAudio/issues/130)).
- Reduce CPU time for stereo Distortion when several voices play at once ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).

### Fixed

- Keep the Basic Usage sample tones inside the [-1, 1] range Unity requires, so the demo no longer clips its blip, hum, and music ([#198](https://github.com/Ambiguous-Interactive/DxAudio/issues/198)).
- Keep the SFX per-play low-pass cutoff intact on 32-bit players, so a cue cannot start with a stale cutoff ([#192](https://github.com/Ambiguous-Interactive/DxAudio/issues/192)).
- Keep short SFX rate-limit windows at their true length after hours of uptime, so rapid cues do not slow down ([#189](https://github.com/Ambiguous-Interactive/DxAudio/issues/189)).
- Stop `SfxThrottle`, `SfxSelection.Forget`, and `MusicDuckReasonTable.Of` from allocating on each call with a non-nullable struct or enum key when scripts compile in Debug mode ([#207](https://github.com/Ambiguous-Interactive/DxAudio/issues/207)).
- Reject DSP graph layouts that would bypass the buffer limit through integer overflow ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).

## [0.4.0] - 2026-11-20

### Added

- Create balanced cues from selected clips, with shuffle, per-take level, low-pass variation, and seeded A/B audition ([#81](https://github.com/Ambiguous-Interactive/DxAudio/issues/81)).
- Add cue pitch and level variation, seeded series audition, and a visual path to the cue's DSP assets ([#81](https://github.com/Ambiguous-Interactive/DxAudio/issues/81)).
- Add a DxAudio authoring window for audio assets, with a DSP node canvas, ordered effects, repair tools, and live dry/wet audition ([#86](https://github.com/Ambiguous-Interactive/DxAudio/issues/86)).
- Reopen saved drawn EQ targets and apply new fits with Undo while keeping generated Bell references ([#89](https://github.com/Ambiguous-Interactive/DxAudio/issues/89)).
- Draw an EQ target in the DSP Chain inspector, compare the fitted response, and save a new chain of Bell filters ([#85](https://github.com/Ambiguous-Interactive/DxAudio/issues/85)).
- Add a `DspFilter` effect and its asset: one state-variable core gives low pass, high pass, band pass, notch, peak and symmetric bell modes, a knob move is ramped rather than stepped, and it allocates nothing per block ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add an `AudioMixBus` for the object that carries the `AudioListener`: Unity hands it the sum of every source, so a chain there holds a master ceiling that no per-voice bus can see ([#74](https://github.com/Ambiguous-Interactive/DxAudio/issues/74)).
- Add a `DspGraphAsset` and attach it to a cue or a music track: named nodes and edges author a parallel signal path, each voice builds its own graph, and the graph inspector shows each branch's delay ([#72](https://github.com/Ambiguous-Interactive/DxAudio/issues/72)).
- Add an engine-free `DspGraph`: each node holds a `DspChain`, an edge fans a node out and sums it back in, and the graph delays the shorter branch so parallel paths stay aligned. It refuses a cycle or an oversized graph before audio runs ([#69](https://github.com/Ambiguous-Interactive/DxAudio/issues/69)).
- Add a delay-line `DspPitchShifter` effect and its asset: it moves a sound from -24 to 24 semitones with two crossfaded read heads, reports its delay in samples, and allocates nothing per block ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add the DSP host: a cue or music track names a `DspChainAsset`, each pooled voice runs its own prepared copy, a player-wide bus runs after it, and a chain or cue inspector shows the live gain reduction of every stage ([#59](https://github.com/Ambiguous-Interactive/DxAudio/issues/59)).
- Add the engine-free DSP chain: an ordered `DspChain` of limiter, compressor, distortion and bit crusher effects that shape an interleaved block in place without allocating ([#27](https://github.com/Ambiguous-Interactive/DxAudio/issues/27)).
- Add a **Clip Load Type** to `MusicTrack`. **Auto** streams a clip longer than 30 seconds and decompresses the rest, the track inspector applies the choice to the clip's import settings, and the library check reports a clip that does not follow it ([#44](https://github.com/Ambiguous-Interactive/DxAudio/issues/44)).
- Add the user manual in `Documentation~/` (install, quickstart, cues, music, ducks and troubleshooting) and a `BasicUsage` sample scene that plays a cue, holds a loop, starts music and ducks it ([#16](https://github.com/Ambiguous-Interactive/DxAudio/issues/16)).
- `MusicPlayer` raises `TrackChanged` and `Stopped`, and both players take `Paused`, which holds every voice at its playhead so resuming continues rather than restarts. The DxMessaging integration adds music requests, duck ids and `AudioPauseRequest` ([#36](https://github.com/Ambiguous-Interactive/DxAudio/issues/36)).
- An **Audio Diagnostics** overlay component lists busy voices with priorities and loop leases, active ducks and their holders, and dropped-cue counts by reason. `SfxPlayer.DropCounts` and `SfxPlayer.TryGetVoiceState` expose the same data. Sampling allocates only while the overlay is enabled ([#14](https://github.com/Ambiguous-Interactive/DxAudio/issues/14)).
- An optional **DxMessaging integration** assembly drives `SfxPlayer` from `SfxPlayRequest`, `SfxLoopRequest`, `SfxLoopStopRequest`, `SfxStopAllRequest` and `SfxMuteRequest`, and broadcasts `SfxLoopStartedMessage` and `SfxCueDroppedMessage`. It compiles only with DxMessaging installed, so the package keeps no dependency ([#26](https://github.com/Ambiguous-Interactive/DxAudio/issues/26)).
- Cue inspector with take start offsets and audition, duck inspector with a composed preview, and a library validation window (**Tools > Wallstop Studios > DxAudio > Validate Libraries**) that reports missing clips, duplicate keys or contexts, and unreachable tracks ([#12](https://github.com/Ambiguous-Interactive/DxAudio/issues/12)).

### Changed

- Group DxAudio editor commands, asset creation, and components under **Wallstop Studios > DxAudio** ([#87](https://github.com/Ambiguous-Interactive/DxAudio/issues/87)).
- Make `DspEffect.Prepare` and `DspChain.Prepare` into `TryPrepare`, which answers a layout the stage cannot run with `false` instead of an exception, so game code reports a bad layout rather than catching one ([#70](https://github.com/Ambiguous-Interactive/DxAudio/issues/70)).
- Require `mode` `editor` on every bridged `test_run`, refuse play mode there, fail a PlayMode source that imports an asset, and name the crash record when the bridge outlives its editor ([#53](https://github.com/Ambiguous-Interactive/DxAudio/issues/53)).
- Compile every assembly with warnings as errors. `scripts/sync_compiler_policy.py` writes the response file and the ruleset beside each assembly definition before a local, gate, or CI build, and both files stay out of the repository and the npm payload ([#40](https://github.com/Ambiguous-Interactive/DxAudio/issues/40)).
- Move the cue, duck and music track inspectors, and the library window, to UI Toolkit with one shared style; audition, the composed duck preview and the clip import write work from the new tree ([#48](https://github.com/Ambiguous-Interactive/DxAudio/issues/48)).
- Require every enum to start with an obsolete `Unknown = 0`, so an unset serialized value is distinguishable from a chosen one; `MusicEase` values shift by one and `MusicClipLoadType` gains the sentinel and a stored ease migrates to its original curve ([#47](https://github.com/Ambiguous-Interactive/DxAudio/pull/47)).
- Format every source type at the 180-character line length the `.editorconfig` already declares, and keep each changelog entry on one line ([#47](https://github.com/Ambiguous-Interactive/DxAudio/pull/47)).
- Local development harness, gates, and MCP tooling for this repository. No package behavior changes.
- Unity CI runs 6000.5 on pull requests and main. The 2021.3 lane moved to a nightly matrix, which runs every supported editor in both states of the optional DxMessaging integration ([#25](https://github.com/Ambiguous-Interactive/DxAudio/issues/25)).

### Fixed

- Include the Basic Usage sample in packages installed from npm.
- Speed up drawn EQ fits with many Bells in the DSP Chain inspector while preserving the fitted response ([#100](https://github.com/Ambiguous-Interactive/DxAudio/issues/100)).
- Fit broad drawn EQ ramps closer to the preview edge at low sample rates with a small Bell budget ([#96](https://github.com/Ambiguous-Interactive/DxAudio/issues/96)).
- Improve drawn EQ cuts and boosts near the preview edge when the sample rate limits Bell centers ([#91](https://github.com/Ambiguous-Interactive/DxAudio/issues/91)).
- Fit the response between draw points to reduce overshoot on narrow EQ targets ([#88](https://github.com/Ambiguous-Interactive/DxAudio/issues/88)).
- Make `npm run check:fast` pass again, and run the assembly warning policy in the fast check, the gate, and CI. The policy fails a hidden warning: a `#pragma warning disable` in shipped code, an assembly response file or ruleset, or a missing warnings-as-errors setting in the engine-free build ([#37](https://github.com/Ambiguous-Interactive/DxAudio/issues/37)).
- Free a voice whose clip audio data was unloaded or failed to load. `AudioClip.UnloadAudioData` and `Resources.UnloadAsset` leave the clip assigned, so a held loop kept its voice and its looping slot, and music reported playback it did not make ([#32](https://github.com/Ambiguous-Interactive/DxAudio/issues/32)).
- Free a voice whose clip was destroyed. Unity keeps the source reporting playback with no clip, so a released loop held its voice and its looping slot for the session. A stranded voice hid idle ones, and music reported playback it did not make ([#15](https://github.com/Ambiguous-Interactive/DxAudio/issues/15)).
- Start music again when a request names the track that a released clip stopped. The selection had not changed, so the request started nothing ([#15](https://github.com/Ambiguous-Interactive/DxAudio/issues/15)).

## [0.3.0] - 2026-11-15

### Added

- `MusicDuckReasonTable<TKey>` hands one `IMusicDuckReason` per key, the same object on every call, for reasons that only code raises. `MusicDuckStack` keys a hold by reference, so a reason made anew per call could not be released ([#18](https://github.com/Ambiguous-Interactive/DxAudio/issues/18)).
- `MusicOverride<TTrack>` takes an optional `isPlayable` check, and `Take` refuses a track that the check rejects. `MusicPlayer` passes `MusicTrack.IsPlayable` ([#19](https://github.com/Ambiguous-Interactive/DxAudio/issues/19)).

## [0.2.1] - 2026-11-15

### Fixed

- `MusicOverride<TTrack>` sees a destroyed Unity track. `Current` gives the context's music while the override track is destroyed, `Take` refuses a destroyed track, and releasing the override announces the context's music again. Generic code compares by reference, so `??` and `== null` treated a destroyed track as music to play.

### Changed

- `package.json` lists its dependencies, which are none, and the runtime assembly takes no precompiled DLL that it does not name. CI fails when an assembly references a package that `package.json` does not list, or when a listed version is not exact ([#7](https://github.com/Ambiguous-Interactive/DxAudio/issues/7)).
- The README's scoped registry covers `com.wallstop-studios`, so other Wallstop Studios packages on npm resolve from the same entry. The package is on OpenUPM too, from 0.1.2.
- `SfxSelection<TKey>.TryFollow` documents that it compares keys for equality only.

## [0.2.0] - 2026-11-14

### Changed

- **Breaking:** `SfxThrottle` and `SfxSelection` are `SfxThrottle<TKey>` and `SfxSelection<TKey>`, with an optional `IEqualityComparer<TKey>`. A game that keys cues by a struct no longer boxes the key on every call: 1,000 calls on warmed struct keys allocated 120,000 bytes before and allocate none now. `SfxPlayer` keys both by `SfxCue`, as before. Replace `new SfxThrottle()` with `new SfxThrottle<YourKey>()`, and the same for `SfxSelection`.

## [0.1.2] - 2026-11-14

### Added

- Releases publish to npm as `com.wallstop-studios.dxaudio`, so Unity can install the package from a scoped registry. Each GitHub Release carries the same tarball and its SHA-256.

### Changed

- The package holds only `Runtime`, `Tests` and the docs. CI, the .NET test project and editor settings stay in the repository.

## [0.1.1] - 2026-11-14

### Fixed

- Voices are `DontSave` only in edit mode, so `FindObjectsOfType<AudioSource>` still finds them in Play mode and a game's own pause-all reaches them.
- `MusicPlayer` destroys its voices with a deferred `Destroy` only.
- The `SfxCue` interval tooltip says loops are never rate-limited.

## [0.1.0] - 2026-11-14

### Added

- `SfxCue`, `SfxVariant` and `SfxLibrary` assets: takes with start offsets, volume, pitch jitter, rate limits, priority, looping, pause behaviour, mixer routing and 3D falloff.
- `SfxPlayer`: a pooled voice player with priority stealing, per-cue rate limits, no-repeat take selection, matched takes (`FollowsTakeOf`), loop handles, a looping voice limit, mute and drop reports.
- `MusicTrack`, `MusicLibrary` and `MusicDuck` assets.
- `MusicPlayer`: music per context with crossfades, reclaiming music that is fading out, overrides by lease, composing ducks with low- and high-pass filters, abandoned-holder sweeps and mute.
- An engine-free core (`SfxVoiceArbiter`, `SfxThrottle`, `SfxSelection`, `MusicDuckStack`, `MusicAttenuation`, `MusicRamp`, `MusicEasing`, `MusicHandOff`, `MusicOverride`, `AudioLoudness`, `AudioMath`) with tests that run on .NET and in Unity.
