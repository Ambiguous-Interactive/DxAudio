# DSP mix bus

`AudioMixBus` runs a chain on a dedicated `AudioListener`. A filter there receives the summed output.
A per-voice bus sees one voice at a time and cannot hold a ceiling over several voices.

- It shapes the whole scene, including sources this package does not play, so it is a master stage and not a group bus.
  Group routing stays with `AudioMixer` groups through the libraries' `MixerGroup` fields and the cue override.
- It adds no buffering. `LatencySamples` is its chain's own: a chain with no lookahead and no window reports zero, and a
  limiter reports its lookahead, 240 samples for 5 ms at 48 kHz.
- Its chain is a recipe like any other. Changing `Chain` selects a prepared slot and asks for a clear at the next block;
  setting the asset that already runs does nothing, so a scene that sets the same bus again does not restart a release.
- A device change re-prepares the chain from `AudioSettings.OnAudioConfigurationChanged`, on the main thread.
- `IsOnListener` checks for the listener. Keep all `AudioSource` components on other objects. A local source can
  take over the filter callback even while silent. The inspector flags either placement problem.
- `SkippedBlocks` counts blocks that no prepared chain could run. Tests feed blocks through `ProcessBuffer`.
- For category processing, author effects on [category mixer groups](#category-mixer-groups).
- Nothing registers with a mix bus and nothing is buffered. Unity has summed each block before the filter runs, so a
  source that starts or stops mid-block is simply present or absent in the next block; there is no source list to keep,
  no crossfade the bus owes, and no stolen voice to report.
- Ducks are untouched. `MusicDuckStack` composes a gain and a filter pair per music voice, and the mix bus runs after
  that, so a ducked voice arrives ducked. A "duck the whole mix" reason would be a new owner on the bus, not a change to
  how ducks compose today.

## Measured

On the 6000.6.7f1 host editor at 48 kHz stereo, Mono with no optimizations:

| Probe                                                  | Result                                          |
| ------------------------------------------------------ | ----------------------------------------------- |
| Two voices, a -6 dB limiter on each                    | peaks 0.5012, sum 1.0024                        |
| The same sum through a mix bus limiter at -6 dB        | peak 0.5012                                     |
| Mix bus with a 5 ms lookahead limiter                  | 240 samples of delay, no more                   |
| Limiter, compressor, limiter; 1,024-frame stereo block | 778 us per block, 27x realtime                  |
| A mix bus block, 64-frame mono, limiter and compressor | 0 managed allocation events over 100,000 blocks |

Two voices that each leave their own bus under the ceiling still sum 6 dB above it, which is the case no per-voice stage
can fix. The mix bus runs once per block, so its cost does not grow with the pool; the chain above is the same work a
per-voice bus would do for every voice.

### Player capture

Edit Mode produced no audio and a Play Mode request over the bridge stalled the host. A
[standalone Windows player](https://github.com/Ambiguous-Interactive/DxAudio/actions/runs/49030445192/job/150812952878) ran the probe at 60 frames per second
on Unity 6000.5.2f1. `AudioRenderer` captured stereo at 48 kHz with four 1,024-frame DSP buffers.

Two synchronized 375 Hz tones each peaked at 0.5. Their sum peaked at 1.0 dry and with separate -6 dB limiters.
One -6 dB listener limiter held the sum to 0.5011872 without skipping a block. Removing the chain restored 1.0.

With a source component on the listener, a trace filter halved every sample. The remote source peaked at 0.125
and the local source at 0.5. Each row had 15 callbacks in the measurement window. The first 12 agreed.

| Playing     | Peak at filter input | Output peak |
| ----------- | -------------------: | ----------: |
| Remote only |                    0 |       0.125 |
| Local only  |                  0.5 |        0.25 |
| Both        |                  0.5 |       0.375 |

The remote sound bypassed the filter. Processing both the local source and then the sum would have produced
0.1875 with both playing. A dedicated listener avoids this routing problem.

For the [clip comparison](audio-design.md#clip-load-type), the same 30-second, 44.1 kHz stereo recording used
Vorbis with preload off. All 18 starts followed a silent control. The wall clock ran from `Play` until the first
capture containing a nonzero sample returned. The audio clock counted sample frames in the captured stream.
Fifteen starts had a 1,025-frame offset. One compressed and two streaming starts had a one-frame offset.
These measurements exclude speaker latency. The test did not flush OS caches.

A drop in `timeSamples` from the final quarter to the first marked a wrap. With five wraps, nearest-rank p95 is
the maximum. Including four frames on either side gives 45 observations per load type. Times below are in ms.

| Load type            | Frame p95 / max near wraps | Frame p95 away | Render call p95 / max near wraps |
| -------------------- | -------------------------: | -------------: | -------------------------------: |
| Decompress On Load   |            17.032 / 17.215 |         17.001 |                    0.086 / 0.198 |
| Compressed In Memory |            17.219 / 17.408 |         17.110 |                    0.385 / 0.454 |
| Streaming            |            16.982 / 16.999 |         16.984 |                    0.056 / 0.096 |

Frame intervals include pacing and decode work. They cannot isolate disk reads or predict slower storage.

## Category mixer groups

1. Create Music and SFX children under Master in one Unity Audio Mixer.
2. Assign each child in the matching library's `MixerGroup` field. Use `SfxCue.MixerGroupOverride` for cue exceptions.
3. Add Unity effects to each group's stack. A Music compressor then sees the music sum, including both crossfade voices.
4. Use the mixer Master stack for that mixer's output. For a scene-wide chain, put `AudioMixBus` on a listener object without an `AudioSource`.

Unity mixes each group's inputs and processes its effect stack before sending the result to its parent.
[Unity Audio Mixer overview](https://docs.unity3d.com/2021.3/Documentation/Manual/AudioMixerOverview.html)

The library fields provide the routing. Unity accepts native DSP plug-ins as custom group effects. Those plug-ins need
platform-specific builds. The managed filter callback has no group target. The recording sink is internal in Unity
2021.3 and 6000.6, and starting `AudioRenderer` capture mutes normal output.
[Native audio plug-ins](https://docs.unity3d.com/2021.3/Documentation/Manual/AudioMixerNativeAudioPlugin.html)
[Unity 6000.6 recording API source](https://github.com/Unity-Technologies/UnityCsReference/blob/6000.6/Modules/Audio/Public/ScriptBindings/AudioRenderer.bindings.cs#L30)
[2021.3 recording API source](https://github.com/Unity-Technologies/UnityCsReference/blob/2021.3/Modules/Audio/Public/ScriptBindings/AudioRenderer.bindings.cs#L29)
[AudioRenderer.Start](https://docs.unity3d.com/2021.3/Documentation/ScriptReference/AudioRenderer.Start.html)

`MusicDuckStack` composes gain and low- and high-pass cutoffs on each music voice before the group sum. A group Duck Volume effect, if
authored, applies independently at its position in the mixer stack. Its gain can change a later compressor's input.

### Playback through sibling groups

The [Windows player](https://github.com/Ambiguous-Interactive/DxAudio/actions/runs/49038135870/job/150837837544)
used Unity 6000.5.2f1 on Windows 11 with a Core i9-13900KF, 48 kHz stereo and four 1,024-frame buffers.
The build created sibling groups under Master and assigned them to the libraries before playback.
Each path had a matching group with its low-pass bypassed. The Music cutoff was 1,000 Hz and SFX used 120 Hz.
Each measurement used 6,000 frames from the first output channel, with a Hann window and a projection at each
tone frequency. Values are peak amplitude in dBFS. Each row had one music voice and one SFX voice.

| Stage                       | SFX, 375 Hz | Music A, 3,000 Hz |
| --------------------------- | ----------: | ----------------: |
| Both bypassed               |      -29.03 |            -29.04 |
| Music filter only           |      -29.03 |            -67.61 |
| SFX filter only             |      -68.63 |            -29.04 |
| Two ducks, gain 0.8 and 0.5 |      -29.03 |            -35.06 |
| Half gain on the listener   |      -35.06 |            -35.06 |

The group filters cut their own tones by 38.57 and 39.59 dB. The other tone did not change at the logged
0.0001 dB precision. Two ducks produced a single 0.5 gain on music. During the 0.8 s crossfade, both decks
played with the ducks held. Music A measured -40.49 dBFS and Music B (4,500 Hz) measured -38.39 dBFS in the
same window. SFX remained at -29.03 dBFS.

The listener callback saw the bypassed sum peak at 0.070003. Halving it reduced both tones by 6.02 dB and
the output peak to 0.035001. This confirms the [dedicated listener](#player-capture) receives the
group outputs. Keep sources on separate objects when using a scene-wide bus.

### Native effect cost

In a [second Windows player run](https://github.com/Ambiguous-Interactive/DxAudio/actions/runs/49042567039/job/150852254026),
Unity 6000.5.2f1 ran on the same Core i9-13900KF with 48 kHz stereo and four 1,024-frame buffers.
After the routing check, the player stopped offline capture. It played the same looping SFX through
the bypassed group and the group with a 120 Hz low-pass. The listener counted blocks and muted device output.

The player alternated which group ran first over five pairs at each voice count. Each pass warmed for
100 frames, then recorded 97 frames at a target of 60 fps. The listener received 74 to 76 blocks per pass.
For each pass, both `Playing Audio Sources` and `Audio Voices` matched the target on all 80 measured frames
(offsets 12 through 91). The table gives the median and nearest-rank p95 of the Audio Profiler's `DSP CPU`
reading across 400 frames per cell.

| SFX voices | Bypassed median | Bypassed p95 | Enabled median | Enabled p95 |
| ---------: | --------------: | -----------: | -------------: | ----------: |
|          1 |            1.5% |         1.6% |           1.5% |        1.6% |
|          8 |            1.6% |         1.8% |           1.6% |        1.7% |

The first bypassed reading at one voice rose from 0.0% to 0.6% across its window. Dropping the first pair
at each voice count left all four p95s unchanged. Only one median moved, from 1.5% to 1.45% with one voice
and the filter enabled. The profiler reports tenths of a percentage point, and adjacent frames often repeat.
The variation across passes was larger than the differences between groups. This test could not resolve
the cost of one low-pass on this machine. Measure heavier effects and other devices separately.

### Managed stage cost

Unity 6000.6.7f1 EditMode on the development host. Each input was 1,024 stereo frames at 48 kHz.
The probe used the same -6 dB limiter asset with zero lookahead and checked its output at the input peak.
It warmed each variant for 128 blocks, then collected 120 timings of 16 blocks. It alternated variant order and reports time per block.

| Stage                                          | Median (us) | p95 (us) |
| ---------------------------------------------- | ----------: | -------: |
| One block copy                                 |        0.44 |     0.58 |
| One voice via `AudioFilterHost`                |      243.49 |   270.49 |
| Eight independent voices via `AudioFilterHost` |    1,940.68 | 2,238.40 |
| One pre-summed block via `AudioMixBus`         |      241.87 |   293.84 |

The probe copies a fresh input for every pass and calls `ProcessBuffer` directly. The pass count scales with active groups. Two categories and a master would need three chain passes per block. These timings cover the managed processing only. They exclude summing,
native mixer effects, audio-thread scheduling, and playback latency.
