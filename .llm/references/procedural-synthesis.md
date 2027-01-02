# Procedural Synthesis

The decision record for DxAudio's composable synthesis effort: a graph asset renders sound, modules
are reused inside other graphs, vibes drive constrained randomization, and runtime control works on
every platform, especially Web. The session plan and step list live in `PLAN.md` (local-only); the
spec documents live in `progress/synthesis/` (local-only). This page holds what is decided and why,
so future sessions do not relitigate it.

## Decisions

### Four sinks

**Decision:** sound reaches the player through four sinks: a baked clip asset, a clip rendered at
warm-up, a live native voice, and a live Web stream.

| Sink                     | Platforms   | Notes                                                                                                                                              |
| ------------------------ | ----------- | -------------------------------------------------------------------------------------------------------------------------------------------------- |
| Baked clip asset         | all         | zero runtime cost; build-time or editor command                                                                                                    |
| Rendered clip at warm-up | all         | `AudioClip.Create(stream: false)` plus `SetData`; Web support is partial and gated by the capability report (R5)                                   |
| Live voice               | native, Web | `DspLiveVoice`: `NativeLiveAudioRingSink` (`OnAudioFilterRead`) on native, `WebLiveAudioSink` on Web, on the audio thread for a graph asset (#538) |
| Live stream              | Web         | `.jslib` Web Audio bridge on one clock (`WallstopStudios.DxAudio.WebGL`, Option B; decided by W1), with 50 ms click-free tab hide/show fade        |

**Reason:** on Web, `OnAudioFilterRead` and the Scriptable Audio Pipeline are unsupported, streaming
clips are unsupported, non-streaming `AudioClip.Create` with `SetData` is partially supported, and
`PlayScheduled` is supported. Mixer support on Web is volume only. Verified against Unity
documentation; the first two sinks are therefore the only paths that run everywhere today, with one
documented Web caveat: the 2021.3 manual describes `AudioClip.SetData` only for Decompress-on-Load
clips, and the 2020.3 manual says Web only replaces a clip's contents and ignores the offset. So
`DspClipSink.TryRender` streams a clip in chunks of at most 4,096 frames elsewhere but fills it with one
whole-clip write on a WebGL player (`DxAudioAudioCapabilities.SupportsClipWriteOffsets`, #227). The WebGL
drive checks that the synthetic clip Web plays has the length and RMS of the player's own render within 1%,
on 6000.5.2f1 only; the capability report turns any other gap into a validator problem. Sources:
[OnAudioFilterRead](https://docs.unity3d.com/2021.3/Documentation/ScriptReference/MonoBehaviour.OnAudioFilterRead.html),
[AudioClip.Create](https://docs.unity3d.com/2021.3/Documentation/ScriptReference/AudioClip.Create.html),
[AudioClip.SetData](https://docs.unity3d.com/2021.3/Documentation/ScriptReference/AudioClip.SetData.html), and
[PlayScheduled](https://docs.unity3d.com/2021.3/Documentation/ScriptReference/AudioSource.PlayScheduled.html)
in the 2021.3 scripting reference, plus the
[Audio in WebGL](https://docs.unity3d.com/2021.3/Documentation/Manual/webgl-audio.html) manual. The Scriptable
Audio Pipeline and Web streaming limits, the volume-only mixer support, and the complete source list are recorded
with citations in the local `progress/synthesis/01-web-platform.md`.

**Reopen if:** Unity ships a managed audio path on Web, or a measured game needs a sink this table
cannot express.

### Web live stream (W1 decision)

**Decision:** live Web synthesis uses Option B — a guarded WebGL assembly (`WallstopStudios.DxAudio.WebGL`) with a
single-clock `.jslib` Web Audio bridge (`DxAudioWebBridge.jslib`), driven by the engine-free `LiveAudioPump` in
`Runtime/Core` with `GainNode`/`StereoPannerNode` ramps and flush-ahead parameter updates (`TryFlushAfter`).

**Reason:** measured head-to-head on headless Chromium 156 and on a real Unity 6000.5.2f1 WebGL build (issue #204).
Option A (alternating `PlayScheduled` runtime clips) failed lead (`398 ms > 150 ms`), rendered parameter latency
(`198 ms > 33.4 ms`, 11.9 frames), and recorded 1 underrun at 200 ms chunks on Unity WebGL, while shrinking Option A
to 20 ms chunks caused underruns and gaps (`23.6 ms`) under a 35 ms hitch plus ~49 `AudioClip` creations per second.
Option B passed every condition: 0 underruns and 0 gaps over 600 s (51,679 chunks, 8 active retained) in Chromium 156
and on Unity 6000.5.2f1 WebGL (`maxLeadMs 111.3 ms`, `paramLatencyMs 15.49 ms` / 0.93 frames, `p95CpuMs 0.30 ms`).

**Reopen if:** Unity fixes WebGL `PlayScheduled` jitter and adds zero-allocation clip reuse with sub-frame parameter
latency.

**Rules for the bridge (#538, measured in Chrome 160):**

- Keep each gain's schedule in the bridge. `AudioParam.value` is late, and `cancelAndHoldAtTime` adds no event when no
  ramp runs, so the next ramp starts at the last event and the level jumps. That click was -9.6 dBFS at a tab hide.
- Call `resume()` from a gesture listener. A call from before the first click or key has no later effect.
- Render nothing while `IPausableLiveAudioSink.IsPaused`. A graph cannot render a frame again, so audio that no one hears
  moves it on.
- After a flush, continue at the first frame that was cut. A new queue for each flush starts 30 ms ahead and is cut again
  in the next frame, so a voice with a change in each frame stayed silent.
- Cancel a schedule from one whole sample after the start of a ramp. Firefox rounds event times to samples, so a cancel at the
  same time removed the event that held the level, and the jump was -6.7 dBFS (#610).
- Judge the output with `scripts/unity/webgl_bridge_render.js`, which renders the bridge in the browser's own engine. A
  model of Web Audio passed the click above. The drive runs with autoplay allowed, so only the Node test covers gestures.

### Web audio thread (#538, Stage 2)

**Decision:** a `DspLiveVoice` with a graph asset renders in an `AudioWorkletProcessor` from `Runtime/Core` itself, which
NativeAOT-LLVM compiles to one WebAssembly module (`.net-tests/Worklet`, `scripts/web_worklet.py`). Messages carry the graph
document and each change. `LiveGraphLink` keeps a silent copy on the main thread for reads and for a fall-back to Stage 1.

**Reason:** one source gives the same samples. `scripts/unity/webgl_worklet_parity.cjs` compares 60 random graphs and 3 factory vibes with .NET bit
by bit. A second DSP in C or Rust would need its own parity tests for each kernel. Burst has no output for a worklet.

**Rules:**

- A module and its sources change together: run `scripts/web_worklet.py --build`. CI builds it again and compares. A new build
  changes only the 16-byte module id when the code is the same.
- `AudioWorkletGlobalScope` has no `TextDecoder` and no `performance`, and the worklet needs a secure context.
- WebKit's `currentTime` stands still for about 1 s after a context starts, so the gap watch begins 0.5 s after the clock moves.
- Run `unity_validation.py drive --engine firefox` (or `webkit`) on a build, or `unity_validation.py listen` without Unity.

**Reopen if:** Unity gives a managed audio callback on Web, or the LLVM compiler for .NET is no longer published.

### Drum loop parity

The WebGL smoke build copies `Samples~/Synthesis` into the validation project. Serve the build over HTTP and
open `index.html?review=drums` to try the sample. `index.html?review=empty` opens the same scene with the
demo disabled for a visual comparison. Use `index.html` without a query for the automated checks.

The build editor renders Tight and Open with seed 81, then stores each bar as 96,000 little-endian floats
beside the player. The player renders the same two bars independently. Each bar goes through two paths.

- Bake to 24-bit PCM with `DspWavWriter`, read it back and fill a mono clip.
- Send the float samples directly through `WebLiveAudioSink`.

The browser records the actual buffer after Web Audio accepts each start. The driver checks 48 kHz mono,
the frame count, finite samples, audible RMS and every absolute error against `2^-20`. A missing or duplicate
play fails. Unity can stop and resume a baked clip on a second node. The shim counts a resume separately
only after an immediate stop, on the same context and buffer, with identical samples. Every bridge start
counts as a play. The report keeps each path's maximum error and sample index. This covers Web Audio inputs.
Browser output resampling, lossy file imports and speakers remain outside the comparison.

### Clip-first

**Decision:** prefer clips. Bake at build time, or render into a clip at warm-up and play it like any
clip. Fall to live voices only where a parameter must keep moving at runtime, and treat that as a
per-platform capability the package reports rather than assumes.

**Reason:** a clip is data: it plays through the existing pooled voice player, costs nothing per
frame, and behaves identically on every platform. Live synthesis spends main-thread time per frame on
Web, where the render happens on the same thread as game code. The warm cache keeps frequently
retriggered cues at zero render cost after warm-up.

**Reopen if:** a sound needs parameter response that a frozen clip cannot give and its render cost
measures cheap enough to run live on the target platforms.

### Own schema

**Decision:** the graph interchange format is DxAudio's own JSON schema (`format:
"dxaudio-graph"`, `version: 1`) with export and import, not Unity's serialized object form.

**Reason:** one node registry then drives the editor menu, validation, and the generated
specification. The schema is diffable, versionable, and readable outside Unity; a refused file can
name the exact node and reason.

**Rule:** declare each setting of a node once, with one `DspNodeBuilder` call in `DspNodeRegistry`. Export, import and
the specification come from that call. Import applies settings in the declared order, so put a setting that resets
another one first. `DspNodePropertyTests` fails for a public setting with no JSON property (#544). The specification asks
a new node for the default and the range of a number, so never declare them. When a node changes a number inside its
range, say so in the `description`. End a key in its unit, such as `decaySeconds`: the specification reads the units in
`DspNodeDescriptor` from the key (#546).

**Rule:** declare each other key of a document once, as a field of an object in `DspGraphSchema`. Export and import go
through the field, the import refuses every key that is not one, and the specification lists it. Write each rule that a
writer needs in the `description`, and check it in `DspSpecificationTests`, which makes a complete document from the
specification alone (#573).

**Reopen if:** Unity ships a serialized-data path that meets those needs without a second format to
keep in sync.

### Modules by reference

**Decision:** a module is a graph asset that other graphs reference as an element and that flattens
at build or render time. Flattening refuses cycles and depth over budget, naming the path. A module
never ships as a pasted copy.

**Reason:** one fix to a module lands in every graph that uses it. Pasted copies drift the moment
the source module changes. Per-instance seed derivation keeps two instances of one module
decorrelated: two rain layers must not sound identical.

**Reopen if:** a measured use needs runtime module structure that flattening cannot express, such as
swapping modules mid-play, and the flatten-then-swap design costs more than a live structure.

### Vibe set

**Decision:** a vibe asset holds ranges and locks over a graph's exposed knobs and offers exactly
three random amounts: mutate (small change), explore (broad search), and roll (fresh candidate set).
Generation renders candidates, measures them with the acoustic kit, rejects invalid ones, and keeps
the best per grid cell.

**Reason:** three amounts separate the three intents a designer has: nudge what exists, search
around it, or start over. Measurement gates keep a vibe from returning a broken sound, and the grid
keeps a batch diverse instead of returning near-duplicates.

**Reopen if:** measured authoring sessions need a fourth intent the three cannot express.

## Invariants every step keeps

Each synthesis step keeps these design contract points, and each has a test:

1. **Bake equals live.** The same graph with the same parameter timeline produces the same audio
   offline and live: bit-identical on one runtime, within 0.1 dB RMS across runtimes.
2. **Same seed, same sound.** Every node derives its own seed from the graph seed, its path and its
   instance index. Editing one module never changes another's output.
3. **Control within two frames.** Parameter targets arrive per frame; the graph smooths per sample.
4. **No allocation, lock or log** on the audio path once warmed.

The random foundation for invariant 2 is [product decisions](./product-decisions.md#composable-synthesis-four-sinks-clip-first)
and the `SfxRandom*` types in `Runtime/Core`. Acoustic measurement lives in `AudioMeasure` under
`Runtime/Core/Dsp/` (step R2, issue #208), the `DspSource` contract plus impact sources
(`DspAdEnvelope`, `DspEnvelope`, `DspNoise`, `DspPolyBlepOscillator`, `DspResonatorBank`) and source-rooted `DspGraph`
live alongside it (step R3, issue #210), the deterministic offline renderer (`DspRenderer` and
`DspParameterAddress`, which names a parameter) sits in `Runtime/Core/Dsp/` (step R4, issue #212), the warm-up clip sink, synthetic cue recipe (`SfxRenderRecipe`,
`DspClipSink`, `DspWarmClipCache`, `DspSourceAsset`), and Web capability report (`DxAudioAudioCapabilities`) live
across `Runtime/Core`, `Runtime/Assets`, `Runtime/Players`, and `Editor/` (step R5, issue #214), and the pluck and
remaining impact sources (`DspKarplusString`, `DspFmBell`, `DspThud`, `DspDust`, `DspParticle`), matching source
assets, and per-cue variation ranges (`SfxRenderKnobRange`, `SfxVariant.FromRecipeVariations`) live in
`Runtime/Core/Dsp/` and `Runtime/Assets/` (step R6, issue #216), and parameter descriptors, port-kind-validated
modulation sockets (`DspPortKind`, `DspParameterDescriptor`, `DspModulationSocket`), and control-rate modulation
sources (`DspDrift`, `DspLfo`, `DspSampleHold`, `DspChance`, `DspPick`) live in `Runtime/Core/Dsp/` (step R7,
issue #218), and reusable graph modules with exposed knobs, per-instance overrides, depth/cycle-checked flattening
(`DspExposedKnob`, `DspKnobValue`, `DspModuleDefinition`, `DspModuleFlattener`), and measured 64-node/128-edge
graph budgets live in `Runtime/Core/Dsp/` and `Runtime/Assets/` (step R8, issue #220), and constrained randomization
vibes (`DspVibeDefinition`, `DspVibeGenerator`, `DspFactoryVibes`, and `DspVibeAsset`) with acoustic quality gates,
2D feature gridding, farthest-point diversity selection, and variant capture live in `Runtime/Core/Dsp/` and
`Runtime/Assets/` (step R10, issue #222), and the sample-accurate clock, 16-step sequencer, pitch quantizer, drum
sources (`DspClock`, `DspStepSequencer`, `DspQuantizer` with the `DspScale` that `DspParticle` shares, `DspKickDrum`, `DspSnareDrum`, `DspHiHat`), declared loop
lengths (`DspLoopLength`), and tail-wrapped loop renderer (`DspLoopRenderer`) live in `Runtime/Core/Dsp/` and
`Runtime/Assets/` (step R11, issue #225), live native synthesis voices (`NativeLiveAudioRingSink`,
`DspLiveParameterChannel`, `DspLiveGraphProducer`, and `DspLiveVoice`) live in `Runtime/Core/`, `Runtime/Core/Dsp/`,
and `Runtime/Players/` (step W2, issue #228), and build-time/editor WAV baking with hash-based skip detection and
WebGL clip chain/graph parity (`DspWavWriter`, `DspBakeHash`, `DspClipProcessor`, `DspAssetBaker`, and
`DxAudioBakeBuildPreprocessor`) live in `Runtime/Core/Dsp/` and `Editor/` (step R12, issue #230), and the
single-source-of-truth node registry and versioned `dxaudio-graph` v1 JSON schema (`DspNodeRegistry`,
`DspNodeDescriptor`, `DspGraphJson`, `DspGraphJsonError`, and `DspGraphJsonEditor`) live in `Runtime/Core/Dsp/` and
`Editor/` (step R13, issue #237).

## Spec documents

The working specifications live in the local-only `progress/synthesis/` tree and load on demand:

| Document                       | Covers                                                                                |
| ------------------------------ | ------------------------------------------------------------------------------------- |
| `01-web-platform.md`           | Web facts and sources, CI lane design, both live-control designs, measurements, risks |
| `02-randomness-spec.md`        | seed derivation, struct RNG, draw rules, distributions, chance modes, adapter         |
| `03-renderer-and-sinks.md`     | source contract, renderer, clip sink, warm cache, capability report                   |
| `04-sources-impacts-plucks.md` | per-source DSP specs, licences, acoustic tests                                        |
| `05-modules-spec.md`           | module data model, flattening, budgets, editor actions                                |
| `06-vibes-spec.md`             | vibe assets, three random amounts, generate-measure-select                            |
| `07-clock-patterns-loops.md`   | clock, step sequencer, drums, loop render, sync                                       |

## Risks

- Web: browsers require a user gesture before audio; iOS silent mode may mute runtime-created clips (manual
  check); `PlayScheduled` can fire early when a tab suspends; baked clips import as AAC on Web, so parity
  compares before import.
- Web rendering runs on the main thread: budget per frame; long beds bake at build time.
- Flattened modules exceed today's 16-node and 32-edge budgets: raise `DspGraph.MaximumNodes` and
  `MaximumEdges` only after R8 measures memory and CPU.
- The pinned `unity-helpers` commit may differ from `main`: verify the R1b adapter against the pin.

## Relationship to the shipped package

Synthesis extends the existing assets and players without replacing them: a rendered clip plays
through the same pooled `SfxPlayer` path as an imported clip, and `ISfxRandom` keeps its single
method so existing implementers are untouched. See [audio design](./audio-design.md) for the shipped
package behavior.
