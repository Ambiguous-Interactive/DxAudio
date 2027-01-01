---
doc_type: tutorial
---

# Synthesize a sound

Make a kick drum from a graph and play it as a cue. You need [DxAudio](install.md) and a scene with one active
**Audio Listener**. The default camera usually has one.

## Play one kick

1. Create an empty GameObject named **Drums**.
2. Save the script below as `Assets/FirstKick.cs` and attach it to **Drums**. Unity adds an **Sfx Player**.
3. Turn down your speakers and press **Play**. Listen for one low thump when the scene starts.
4. Stop Play Mode, change `FrequencyHz` from `50f` to `95f` and press **Play** again. The body of the kick rises in pitch.

<!-- snippet: unity file -->

```csharp
using UnityEngine;
using WallstopStudios.DxAudio;

[RequireComponent(typeof(SfxPlayer))]
public sealed class FirstKick : MonoBehaviour
{
    private DspKickDrumAsset _kick;
    private DspGraphAsset _graph;
    private SfxCue _cue;
    private SfxLibrary _library;

    private void Start()
    {
        _kick = DspKickDrumAsset.Create(new DspKickDrumOptions { FrequencyHz = 50f });
        _graph = DspGraphAsset.Create(
            new DspGraphOptions
            {
                Nodes = new[] { DspGraphNode.ForSource("kick", _kick), new DspGraphNode("out", null) },
                Edges = new[] { new DspGraphEdge("kick", "out") },
                OutputNode = "out",
            }
        );
        SfxRenderRecipe recipe = new(new(_graph) { Seed = 81UL, LengthSeconds = 0.5f });
        _cue = SfxCue.Create(new SfxCueOptions(new[] { new SfxVariant(recipe) }) { Key = "kick" });
        _library = SfxLibrary.Create(new(_cue) { VoiceCount = 1, LoopingVoiceLimit = 0 });
        SfxPlayer player = GetComponent<SfxPlayer>();
        player.Library = _library;
        if (!player.Play("kick"))
        {
            Debug.LogError("FirstKick could not start the kick cue.", this);
        }
    }

    private void OnDestroy()
    {
        Destroy(_library);
        Destroy(_cue);
        Destroy(_graph);
        Destroy(_kick);
    }
}
```

The `kick` source generates the samples. The edge carries them to `out`, a junction that passes them through.
The clip renderer triggers the kick at frame zero because nothing else drives its `trigger` input.
You can put an [effects chain](effects.md) on `out` in place of `null`.

Assigning the library prepares its cues. The player renders the recipe into a reusable clip and plays it on a
pooled voice. For a cue outside the library, call `player.Warm(cue)` during loading and check its return value
before you call `player.Play(cue)`. If the Console shows an error or the voice stays silent, check the
[listener and the cue](troubleshooting.md).

The script owns the four assets it creates. Destroy the GameObject to release them together with its player.
If you load assets from your project, leave those out of `OnDestroy`.

## Save a recipe in the project

1. In the Project window, use **Create > Wallstop Studios > DxAudio > DSP** to make a **Sources > Kick Drum**
   and a **Graph**.
2. Give the graph two nodes. Name the first `kick` and assign the drum to **Source**. Name the second `out`
   and leave it empty. Add an audio edge from `kick` to `out`. Leave **Input Node** blank and set **Output Node** to `out`.
3. [Create a cue](cues.md) with one variant. Leave **Clip** empty, expand **Render Recipe**, turn on **Enabled**
   and assign the graph. Set **Seed** to `81` and **Length Seconds** to `0.5`.
4. Add the cue to your library and play it by key as in the [quickstart](quickstart.md).

Choose a length that includes the decay. A recipe accepts 0.001 to 60 seconds, one or two channels and 8,000
to 192,000 Hz. Zero in the channel and sample rate fields selects mono and 48,000 Hz.

A recipe stores the graph, seed and knob settings. Keep the graph, node names, settings and render format fixed
to reproduce a take. A new seed varies sources that use randomness, such as noise. To vary this kick, change
its frequency or decay. The library draw seed controls which take the player picks.

In code, make several takes of one recipe with a range for each setting that changes. Each take has its own seed, and
the same recipe and ranges give the same takes again:

<!-- snippet: unity statements SfxRenderRecipe recipe -->

```csharp
SfxRenderKnobRange[] ranges = { new(new("kick", "frequency"), 45f, 55f) };
SfxVariant[] takes = SfxVariant.FromRecipeVariations(recipe, 4, ranges);
SfxCue cue = SfxCue.Create(new SfxCueOptions(takes) { Key = "kick" });
```

To give those takes a context, a level or a start time, add options at the end, such as `new() { Context = "wood" }`.

To hold a pure tone, use a **PolyBLEP Oscillator** as the source and set its **Waveform** to **Sine**. A sine has
no harmonics, and it starts at frame zero. The other waveforms add 8 samples of delay.

## Turn the kick into a rhythm

Add a **Clock** and a **Step Sequencer** from the same **Sources** menu. Use two modulation edges.
Connect the clock to the sequencer's `trigger`, then the sequencer to the kick's `trigger`.
For each edge, enable **Is Modulation**, set **Parameter Key** to `trigger` and leave **Attenuator** at 1.
Keep the audio edge from `kick` to `out`.

Leave **Seconds Per Pulse** at zero. Set the clock's **Bpm** to 120 and **Division** to 4 steps per beat.
Set the sequencer's **Output Mode** to **Gate**.
Each step lasts 0.125 seconds. A positive step sends a pulse and a zero rests.
Try `1 0 0 0 1 0 0 0 1 0 0 0 1 0 1 0`. Set **Length Seconds** to `2` and play the cue.
You should hear four steady kicks and an extra kick at 1.75 seconds. The clip stops after step 16.

A pattern holds 1 to 16 steps. For a looping drum part in code, start with
`DspLoopRenderer.TryCreateDrumPatternModule`. It adds a snare and hi-hat on the same clock.
Use `DspLoopRenderer.TryRenderLoop` to render a full loop with a warm-up pass for tails.

<!-- snippet: unity statements -->

```csharp
DspDrumPatternOptions options = new()
{
    Bpm = 96f,
    Bars = 2,
    KickPattern = "1 0 0 0  0 0 1 0  1 0 0 0  0 0 0 0",
    SnarePattern = DspStepPattern.Hits(16, 4, 12),
};
if (!DspLoopRenderer.TryCreateDrumPatternModule(options, out DspModuleDefinition drums, out string error))
{
    Debug.LogError(error);
}
```

A `DspStepPattern` takes text, numbers or the steps to hit, where the first step is 0. The loop lasts exactly the
**Bars** that you set, so each pattern must repeat evenly in it. A 6-step pattern needs 3 bars of 16 steps. If the
patterns do not fit, the error tells you how many bars to set. If a pattern has a bad step, the error names the step.
In a graph asset, the problem names the node and the step.

## Hold a pad

A **Tone Bank** holds a chord until the recipe ends. Add one from the **Sources** menu, put it in a graph with an
audio edge to `out`, and give it 1 to 64 tones. **Ratio** multiplies the base frequency, so 1.5 is a fifth above
it. **Amplitude** sets each level against the others. If a tone has a ratio or an amplitude that is not valid, the
graph's problem names the node and the tone.

Raise **Drift Depth** to let each tone swell on its own. **Drift Seconds** sets how slowly. The recipe seed fixes
the drift, so a take always swells the same way. For a slow beat, give two tones the same ratio and raise
**Detune Cents**.

For one steady tone, use a **PolyBLEP Oscillator** with its **Waveform** set to **Sine**.

## Shape a sound with a gate

An **Envelope** rises when its gate opens, holds for as long as the gate stays open, and fades when it closes. Add one
from the **Sources** menu to fade a sound, or to move a filter or a pitch. The stages are **Attack**, **Hold**,
**Decay**, **Sustain** and **Release**. A new gate starts from the current level, so a repeated note does not click.

1. Set the **Output** of the envelope to **Control**.
2. Add a modulation edge from the envelope to the parameter that it moves, such as the `frequencyHz` of an oscillator.
   The parameter becomes **Offset** plus the envelope times **Attenuator**. For a sweep from 400 to 600 Hz, set
   **Offset** to 400 and **Attenuator** to 200.
3. Add a modulation edge from a **Clock** or a **Step Sequencer** to the envelope's `gate`. The gate opens where the
   signal rises to 0.5 and closes where it falls below, on the exact frame. The **Pulse Width** of the clock sets how
   long it stays open. For a sequencer, raise **Gate Pulse Frames** from 1, for example to 4,800 for 0.1 seconds.

With no wire and no knob on its gate, the envelope plays once at the start of the clip and does not sustain. To
hold a note on a live voice, set `gate` to 1, and to 0 when the player lets go:

<!-- snippet: unity statements DspLiveVoice voice -->

```csharp
DspParameterAddress gate = new DspParameterAddress("envelope", "gate");
bool opened = voice.TrySetParameter(gate, 1f);
// Later, when the player lets go of the key:
bool closed = voice.TrySetParameter(gate, 0f);
```

The note sounds about 15 ms later and does not click. If you close and open the gate in one update, the note starts
again. If you open and close it in one update, the envelope stays silent. For a note on an exact frame, use
`TryScheduleParameter`. It plays after the audio that is already queued, up to about 0.1 seconds later.

An edge moves its parameter every 32 frames, which is 0.67 ms at 48,000 Hz. A 10 ms attack on a gain then makes about
15 small steps. If you hear them, use a slower attack.

## Make a glass sing with a bow

A **Resonator Bank** rings when a strike hits it. It can also sing under a bow, as a wet finger makes a glass sing, for
as long as its gate is open.

1. Add a **Resonator Bank** from the **Sources** menu. Set its **Ratio Set** to **Glass** and its **Decay Seconds** to 4.
2. Add a modulation edge to its `gate`, as for an envelope, or open the gate on a live voice:

<!-- snippet: unity statements DspLiveVoice voice -->

```csharp
DspParameterAddress bow = new DspParameterAddress("glass", "gate");
bool started = voice.TrySetParameter(bow, 1f);
// Later, when the finger leaves the glass:
bool stopped = voice.TrySetParameter(bow, 0f);
```

When the gate closes, the modes fade in **Decay Seconds**. These settings move the bow, and a wire or a live voice can
change both while the glass sings:

- **Bow Velocity** sets how loud the modes sing. At 1 they have the loudness of a sine wave at half of full scale, for any
  pitch and ratio set. Only modes that fade within a few cycles are quieter. Near 1 the peaks of many modes can go above
  full scale, so put a **Limiter** after them. At 0 the bow stops the modes. For a slow swell, wire an **LFO** to
  `bowVelocity`.
- **Bow Pressure** sets how fast the sound starts and how bright it is. It is almost at its full level after 2 seconds at
  0, 0.2 seconds at 0.5 and 0.02 seconds at 1.

A strike sounds with the bow or without it. With a wire or a knob on its `gate`, a clip does not strike the bank at its
start. To strike it too, set `trigger`.

For the pitches of your own glass or bell, fill **Custom Ratios**. Each number multiplies **Base Frequency Hz** into the
pitch of one mode, such as 1, 2.76 and 5.4 for a metal bar. The list replaces the **Ratio Set**. Set **Mode Count** to
the number of ratios, here 3, because more modes go on above the last ratio. If a ratio cannot play, the graph's problem
names the node and the ratio.

## Start, hold or mute a source with a knob

A graph can be a node of another graph, as a module. To start a source differently in each place, expose its `trigger`
or `gate` as a knob, and set that knob on the module node:

- 0 mutes a source that waits for a trigger, such as an envelope or a drum. An oscillator or a noise source does not
  wait, so it still plays.
- 1 on a `gate` opens it at the start and holds it.
- A value above 0 on a `trigger` plays the source once at the start, and at the start of each pass of a loop. For a
  drum, a bell, a string, a thud or a resonator, the value is the strength of the hit. It replaces the **Velocity**
  of a source that has one.

<!-- snippet: unity statements DspSourceAsset envelopeAsset -->

```csharp
DspGraphNode envelope = DspGraphNode.ForSource("envelope", envelopeAsset);
DspGraphAsset pad = DspGraphAsset.Create(
    new DspGraphOptions
    {
        Nodes = new[] { envelope },
        OutputNode = envelope,
        ExposedKnobs = new[]
        {
            new DspExposedKnob("Hold", new DspParameterAddress(envelope, "gate"), defaultValue: 0f, minimumValue: 0f, maximumValue: 1f),
        },
    }
);
DspGraphNode held = DspGraphNode.ForModule("held", pad, new[] { new DspKnobValue("Hold", 1f) });
DspGraphNode muted = DspGraphNode.ForModule("muted", pad, new[] { new DspKnobValue("Hold", 0f) });
```

The source starts each time that the graph starts: in a clip, on a live voice, and at each play of a cue that has the
graph as its effect. If a recipe or a vibe sets the same parameter, its value replaces the one on the module node. So
does a change that you make to a live voice before its first block.

## Stack detuned saws

The **Waveform** of a **Tone Bank** can also be **Saw**, **Square**, **Triangle** or **Pulse**. For a thick saw
stack, set it to **Saw**, add seven tones with a ratio of 1 and set **Detune Cents** to 12. The detuning runs evenly
from the first tone to the last. A stack never peaks higher than one tone, and it starts about as loud as it goes
on. The recipe seed fixes how the tones beat against each other.

For a wide sound, raise **Stereo Width**. At 1, neighbors in pitch take turns on the far left and the far right. Both
sides stay equally loud. Render the recipe in stereo to hear it: the width does nothing on a mono output. In 3D and on
a mono speaker, a wide stack sounds like the narrow one, up to 3 dB quieter.

You can lower **Detune Cents** to 0 while a stack plays. The tones then share one pitch, where they could cancel each
other for good. Instead they shift a little, and within about a second the stack is about as loud as before. Narrow
pulses can stay a few decibels quieter.

For a stack on each note of a chord, repeat the whole chord: 1, 1.25, 1.5, then 1, 1.25, 1.5 again, and so on. If
you list all the copies of one note first, the low notes end up flat and the high ones sharp.

## Keep random pitches in key

A **Particle** makes short pings at random times, and moves them to a new random pitch **Random Rate Hz** times a
second. Without a scale, most pings fall between the notes of your music. To keep them in key, add one from the
**Sources** menu and fill in its **Scale**: the notes in semitones above **Base Frequency Hz**, such as 0, 2, 4, 7 and 9
for a major pentatonic scale. The notes repeat in every octave. Each hop picks one that is within **Spread Semitones**
of the base, and all of them are equally likely. If the spread holds no note, the hop takes the nearest one. The recipe
seed fixes the order of the notes.

In code, use a named scale or write your own notes:

<!-- snippet: unity statements -->

```csharp
DspParticleAsset chirps = DspParticleAsset.Create(
    new DspParticleOptions { BaseFrequencyHz = 587.33f, Scale = DspScale.MajorPentatonic }
);
DspParticleAsset chord = DspParticleAsset.Create(DspParticleOptions.Default.WithScale(new DspScale(0f, 4f, 7f)));
```

If a note is not a finite number, or there are more than 24, the graph's problem names the node and the reason.

## Find variations with a vibe

A **Vibe** describes a family of sounds. Expose the kick's `frequency` and `decay` parameters as named knobs
on the graph. Create **DSP > Vibe**, assign the graph as its template and give the frequency knob a range of
45 to 95 Hz. Lock the decay knob to keep the same tail.

Call `DspVibeAsset.TryGenerate` with a seed and the number of takes you want. Choose `Mutate` for small changes,
`Explore` for uniform draws across the ranges or `Roll` for new seeds and the range shapes you authored.
Check the returned error on failure. On success, check `result.Selected.Count` before picking a candidate.
The quality gate can reject a batch. Pass an accepted candidate to `TryCaptureVariant` to keep its settings
in a recipe. Put the returned variant in the takes that you give `SfxCueOptions`, and pass the options to
`SfxCue.Create`.

You can also make the graph and its vibe in code:

<!-- snippet: unity statements DspKickDrumAsset kickAsset -->

```csharp
DspGraphNode kick = DspGraphNode.ForSource("kick", kickAsset);
DspGraphAsset graph = DspGraphAsset.Create(
    new DspGraphOptions
    {
        Nodes = new[] { kick },
        OutputNode = kick,
        ExposedKnobs = new[]
        {
            new DspExposedKnob("Pitch", new DspParameterAddress(kick, "frequency"), defaultValue: 50f, minimumValue: 40f, maximumValue: 120f),
            new DspExposedKnob("Tail", new DspParameterAddress(kick, "decay"), defaultValue: 0.3f, minimumValue: 0.1f, maximumValue: 1f),
        },
    }
);
DspVibeAsset vibe = DspVibeAsset.Create(
    new DspVibeOptions
    {
        Template = graph,
        Ranges = new[] { new DspKnobRange(kick, "Pitch", 45f, 95f) },
        Locks = new[] { new DspKnobLock(kick, "Tail", 0.3f) },
    }
);
if (!vibe.TryGenerate(DspVibeAmount.Roll, seed: 81UL, selectCount: 4, out DspVibeBatchResult result, out string error))
{
    Debug.LogError(error);
}
```

When the sequencer drives the kick, the generator measures the pattern you wrote. Try a zero on the first
step to leave the first 0.125 seconds silent. A kick with its default trigger still plays at the start.

## Choose when to render

- **At edit time.** For a fixed sound, open the saved cue's Inspector menu and choose **Bake Synthetic Variants to WAV**.
  This assigns the imported clips and keeps the recipes. An assigned clip takes precedence. Bake again after edits
  or clear **Clip** to use the recipe. **Tools > Wallstop Studios > DxAudio > Bake All Synthetic Cues** processes the project.
- **At load time.** Use a recipe for short sounds that depend on game settings. Native and Web players can reuse the
  rendered clip. On Web the renderer writes the whole clip at once. Keep clips short and start browser playback
  from a click or tap.
- **During play.** For continuous parameter changes, use `DspLiveVoice`. It plays in native players and in
  [WebGL](#play-a-live-voice-on-webgl).

## Name a node or a parameter

A `DspParameterAddress` names one parameter: the node that holds it and the key. In a chain, add the position of an
effect, from 0. An edge takes two nodes or their names.

<!-- snippet: unity statements DspSourceAsset clockAsset, DspSourceAsset kickAsset, DspChainAsset toneAsset, DspLiveVoice voice -->

```csharp
DspGraphNode clock = DspGraphNode.ForSource("clock", clockAsset);
DspGraphNode kick = DspGraphNode.ForSource("kick", kickAsset);
DspGraphNode tone = new DspGraphNode("tone", toneAsset);
DspGraphEdge[] edges =
{
    DspGraphEdge.ForModulation(clock, new DspParameterAddress(kick, "trigger")),
    new DspGraphEdge(kick, tone),
};

// In the graph that plays, set the frequency of the first effect of "tone".
bool queued = voice.TrySetParameter(new DspParameterAddress("tone", "frequencyHz", 0), 900f);
```

Without a position, the result depends on what uses the address:

- `TrySetParameter`, `TryScheduleParameter` and the knobs of a recipe set each effect that takes the key.
- A knob value on a module node, or an initial parameter of a graph, sets the first effect that takes the key.
- An edge needs exactly one effect that takes the key. Add the position when there are more.

Knobs and initial parameters save the position in front of the key, as in `0.frequencyHz`. A `DspParameterAddress`
reads that text too, so `new DspParameterAddress("tone", "0.frequencyHz")` equals the address above. To change a node
inside a module node, use its path, such as `drums/kick`. An edge joins nodes of one graph, so it takes no such path.

## Schedule a change from a callback

Use `NextSchedulableFrame` on a renderer, live producer or voice. Check the
result of `TryScheduleParameter`. Between renders, the first available frame
equals `DspRenderer.GraphFrameCursor`. It can be ahead of `RenderedFrames`
when only part of a block has been delivered.

A scheduled setter can schedule another event for the next frame or later.
A source or effect processing audio can schedule an event after the current
block. For example, while processing 64 frames starting at frame 128, frame
192 is the first eligible frame. A request for frame 191 returns false.
An event can shorten a block. Read the property inside the callback to get
the actual boundary.

On a live voice, schedule from the main thread between pumps. For example,
`voice.TryScheduleParameter(voice.NextSchedulableFrame, new("note", "gain"), 0.5f)`
changes the gain after the audio already rendered. Use scheduled changes
for an uninterrupted timeline. An immediate `TrySetParameter` update drops
queued audio and does not rewind the graph, so a pattern jumps ahead by up to
about 0.1 seconds. A 5 ms crossfade hides the cut. A trigger or a gate starts
after the crossfade, so its attack stays sharp. A level that you set in the
same update starts with it, without a fade.

Changes at the same frame run in the order you scheduled them. The timeline
holds up to 65,536 events, including those kept for replay after reset.
Clear events between passes when you no longer need them.

## Queue a level and a hit together

Bind each control once with `DspLiveVoice.TryBindParameter`. Queue changes with `TrySetBoundParameter`
and the slot, or with `TrySetParameter` and the address. Each slot keeps its latest value, and a gate also gets the
last value that it replaced on the other side of 0.5. A pump applies readable levels before write-only triggers,
even if you bound the trigger first. The same rule applies to `DspLiveGraphProducer.DrainParameters`.

With a producer, call `WarmParameter` for each key and check the result before streaming.
For offline rendering, use `DspRenderer.TryWarmParameter`. In both cases a broadcast
reserves one saved value per distinct effect in the rack. This includes
effects that might start accepting the key later. An address with an effect, such as `0.gain`, reserves
one value. Even a trigger can become readable on a custom stage. Warmup fails if the
renderer cannot save those values within its limit of 1,024. It also caches up to 1,024
paths and keys, including aliases for the same effect. If a queued level cannot fit,
it and hits on that node stay pending. Prepare the graph again and warm fewer controls.

Register triggers as write-only when building a custom module. If a level's descriptor says
you can read it but its getter returns false, the level stays pending until the getter works.
A custom key without a descriptor counts as a trigger while its getter returns false.
Once a level setter refuses a value, the pump waits for that level to become readable
again, even without a descriptor.

If a level setter returns false, the level and hits on that node stay pending. Other nodes
can still play. If a level setter throws, the pump stops and leaves the level pending. A newer
write replaces the value in either case. A replacement still waits for each control
that refused an earlier value, even if another stage also refuses the replacement.
When a reload creates new effects, keep the same order.

A broadcast visits each matching stage in order, even if two stages use the same effect
instance. When several stages declare the same level, the level and hits on that rack wait
until all can read it.
A stage still counts if it keeps its level descriptor while bypassed. If a later stage
becomes hidden, refuses the value or throws, a retry resumes where it stopped. A new
write (even of the same value), reset, change of producer or chain edit starts from the
first stage again.

A key shared with a write-only trigger counts as one hit. If it sets a level before the first
trigger, the pump sends it ahead of ordinary hits. When several shared keys arrive
together, the pump applies their leading levels before firing the first trigger.
The pump skips levels that are still hidden when it first reaches them. A trigger can
enable a later stage. The pump saves its first readable value before writing it.

For example, stage zero may use `gain` to open a gate that lets stage one accept a level.
Sending `gain` visits stage zero first. If the gate instead needs to hear the new level,
bind `1.gain` and `0.gain` as separate controls. The pump then applies the level at stage
one before firing the trigger at stage zero, even if you bound the trigger first.

A refused level or an exception before the first trigger setter keeps the hit pending.
The pump retries that level before sending other hits on the rack, even if the getter
stops working in the meantime. Once the first trigger setter starts, the pump never
retries the hit.

Direct and scheduled changes still call every setter for a shared key, even if a stage
cannot report its level. When a trigger becomes a level, the renderer saves the
first value it can read before writing. Warming or scheduling the key again
also checks for a newly readable level. `Reset` restores that value even after
`ClearEvents`. Each distinct effect and key uses one of the 1,024 saved values.
An indexed key can save space on a large rack.

Scheduled changes keep the slot or shared key you chose. If you add a stage
before playback, the event skips it unless you reserve that effect and key.
Call `TryWarmParameter` again or schedule a new value for the key before
rendering. A new stage can then receive the earlier event and rewind on reset.
If a pending command only inspects a new stage, the earlier event still
skips it. The command binds the stage when it calls its setter.

A change posted by a stage waits until the broadcast returns. Use keys such as `0.gain` to
address stages independently. Avoid sending both `gain` and `0.gain` for the same level in
one pump. They occupy separate slots.

Edit a `DspGraph` between calls on its owning thread. While the graph prepares, assigns
seeds, processes audio, resets or reads a modulation socket, a callback cannot add a node
or wire, change a node path or prepare the graph again. These operations return false.
A nested reset or process call has no effect. A nested render returns zero frames.
A nested pump leaves the queue intact. Prepare or reset the pump between calls.
Clip processing returns false while the graph is busy.
Retry after the original call returns. These checks do not synchronize threads.

Finish pending updates before replacing an effect. Add, remove or clear stages between pumps,
then warm the changed keys again. Editing a chain from its parameter getter or during a live
batch throws `InvalidOperationException`. A refused level follows its effect through
a reorder for a shared key. If a trigger moves ahead of that level, the hit
waits. Restore the order or cancel the batch and send separate indexed writes.

A refused level cannot move between a source and a rack with the same path.
Within a rack, an indexed retry waits for the same effect in the same slot.
A new rack can reconnect a recreated effect at the same index. For a shared
key, its first slot must stay the same. If the match is ambiguous, call
`DspLiveParameterChannel.ClearPending` and post the new levels before sending
hits. On a voice, `StopLive` clears the pending batch and resets playback.
After editing the graph, prepare it again before draining hits.

To switch graphs in response to a parameter change, save the request and call `TryPrepare`
after the outer call returns. The renderer, producer and voice refuse a new graph during
a parameter callback, including a scheduled change, modulation or reset. Reset follows
a moved effect and skips removed effects. If a saved level becomes a trigger, reset skips
it. If a declared level becomes unreadable, reset waits for it to reappear.

A control callback also blocks setup on the graph, its chains, effects and
sources. This includes setup through another graph that uses any of those
objects. Check the return value from `TryPrepare`. Wait until the callback
returns to try again. A graph with separate objects can still run.

If two slots share an effect, a control on that effect has one underlying
knob. Each modulation wire can change its output. Reset restores the knob
once, even if the effect moved. Use separate instances for independent knobs.

A prepared modulation wire follows its effect within the chain. Removing it leaves
the wire inactive, even if another effect has the same key. To inspect the connection
after an edit, pass the current stage index to `TryGetModulationSocket`. To connect a
replacement or switch between a level and a trigger, call `DspGraph.TryPrepare`, then
prepare the producer or renderer again. A producer can reuse a matching graph layout.

A setter can post another change. Pending changes from a setter hold back hits on that node.
Hits on other nodes can still play. When a hit posts its own key again, the next pass checks
the key before sending other hits. A new level takes effect first. A repeat hit waits its turn
behind the other hits in the batch, even across pump calls.

Call `DspLiveGraphProducer.Reset` between drains. A call inside a drain has no effect.
This keeps a reset from undoing a mute just before its hit, even when a setter throws.
To stop a voice from a setter or render callback, call `StopLive`. The voice cancels
queued changes, discards the current block and resets after the callback returns.
Later scheduled changes wait, including those at the same frame. `StartLive`
returns false if the first pump stops the voice. An explicit restart plays the
timeline again from frame zero.

If a separate call such as `TryGetModulationSocket` stops a voice, playback stops at
once. The next start, pump, bind, schedule or prepare rewinds the graph first. You can
post new targets after the stop. The voice ignores posts from the setter restoring
the old value during this rewind. If you edit the graph first, the next prepare restores
the captured levels on the original objects before it takes a new snapshot.

If a setter throws while restoring a level, the exception reaches the caller. The renderer
still rewinds and clears its buffered audio. A voice retries an unfinished reset before
rendering again. While a level refuses its original value or stays hidden, `StartLive`
returns false and the voice stays silent. A new worker post waits for recovery.
A reset callback cannot schedule another hit. A retry also ignores `TrySetParameter` from that callback.
Until reset succeeds, both `DspRenderer.Render` overloads return zero frames. The live
producer leaves triggers in the channel. Preparing any graph retries the old reset first.

A failed reset has no timeout. A late retry must never play a note at a stale gain.
Check the error from `TryPrepare`. Make the old level readable and let it accept
its original value. If you retired the effect, remove it from every chain that
uses it. Reset skips removed effects and levels that now declare a write-only
trigger. For a permanently unavailable source, use a new renderer, producer or
voice with a fresh graph.

If the device changes during this wait, the next start or pump uses the latest
layout. A refused write still holds back hits on its node. If you remove the
target, cancel the pending batch with `DspLiveParameterChannel.ClearPending` or
`DspLiveVoice.StopLive`. Clearing the queue keeps the reset requirement. Post
new commands after the cancellation or a successful explicit prepare.

Each pass checks which controls you can read, even on a warmed effect. The pump takes up to
three passes and leaves unfinished work for the next pump. `DrainParameters` counts each
update once per drain that applies any part of it. A level and its trigger can count in
separate drains if a refusal delays the trigger.
A hit can enable a bypassed stage. The pump checks the remaining keys before the next hit.
A worker can replace a pending level during a pass. Once a pass takes a hit, a new hit on that
slot waits for a later pass. For precise timing or multiple strikes on the same key, use
`TryScheduleParameter` with the frame of each change.

`ClearPending` also cancels unsent changes that the pump has taken from the channel. A change
already committed to a setter can finish. To replace the batch, write the new values after
`ClearPending` returns. During a drain or a clear, `TryReadNext` returns false.

## Change the output device during live playback

`DspLiveVoice` prepares the graph again at the new rate. Playback restarts at frame zero with
the same seed. A stopped voice stays stopped. The first sample uses the requested volume and pan,
including mute. Compatible graphs keep their bound slots and the levels you set. The voice handles
pending level changes before it fires queued triggers. A trigger that already fired stays spent. A gate that you hold
open opens again, so its note starts again, and a gate that you closed stays closed. The new timeline has none of your
scheduled events, so schedule them again. A held gate stays closed if the last lost event for it was a close. A trigger
or a gate that a module knob sets starts again with the graph, unless you set that gate.

If an applied level becomes unreadable or refuses its saved value, the voice stays silent.
It retries on the next audio configuration change. You can also call `StartLive` after you
fix the level. A removed control or a level that became a trigger on an edited graph no
longer receives the old value.

During setup, `TrySetParameter` rejects writes from the setup thread. This keeps a getter
from firing a hit while the voice restores its bindings. Check the return value on worker
threads too. A write can fail while the voice has no prepared graph.

For a new graph, call `TryPrepare`, bind its controls and set the volume and pan before
`StartLive`. An explicit preparation starts at full volume and center pan.

## Size the live audio buffer

On native players, `DspLiveVoice` renders ahead in whole chunks. The default 100 ms lead and
512-frame chunks fit at 192 kHz. Each ring segment holds up to 65,536 frames. The last chunk
must fit even if playback is just one frame short of the target lead.

Check the error from `TryPrepare` if the voice cannot start. Reduce the lead or chunk size
and try again. The minimum lead is 10 ms.

## Play a live voice on WebGL

`DspLiveVoice` needs no setup in a WebGL build, and you use the same calls as in a native player:

<!-- snippet: unity statements DspLiveVoice voice, DspGraphAsset graph -->

```csharp
if (voice.TryPrepare(graph, seed: 17UL) && voice.StartLive())
{
    DspParameterAddress cutoff = new DspParameterAddress("tone", "frequencyHz", 0);
    if (voice.TryBindParameter(cutoff, out int cutoffSlot))
    {
        voice.TrySetBoundParameter(cutoffSlot, 1_200f);
    }

    voice.TrySetVolume(0.85f);
    voice.TrySetPan(0f);
    int underruns = voice.UnderrunCount;
    double lastPumpMs = voice.LastPumpMilliseconds;
    double peakPumpMs = voice.PeakPumpMilliseconds;
}
```

A browser allows no sound before the first click, touch or key press. A voice that starts earlier, such
as one with **Play On Enable**, waits for that input and then plays from its beginning. Your game needs no
code for it.

When the browser tab hides, the voice fades out over 50 ms and pauses. When the tab shows again, the voice
fades back in and goes on. It drops the audio that waited in the queue, up to the render lead. The voice also
pauses when the page loses the focus while `Application.runInBackground` is off, because Unity then runs no frames.

The voice plays through Web Audio, beside Unity's mixer:

- It follows `AudioListener.volume` and `AudioListener.pause`. A pause makes the voice silent, but its graph goes on.
- Of the `AudioSource` settings, only `ignoreListenerVolume` and `ignoreListenerPause` have an effect. Mixer groups,
  audio filters and 3D sound have none. Use `TrySetVolume` and `TrySetPan`.

A voice with a `DspGraphAsset` renders on the browser's audio thread, so a slow frame or a garbage collection
does not interrupt it. You do nothing for this. `RendersOnAudioThread` tells where a voice renders:

| The voice renders on | When                                                                                                  | A long frame                                       |
| -------------------- | ----------------------------------------------------------------------------------------------------- | -------------------------------------------------- |
| The audio thread     | The graph is an asset with only nodes from this package, and the page comes from `https` or localhost | Does not interrupt the sound                       |
| The main thread      | In each other case                                                                                    | Makes a gap after the render lead (100 ms default) |

- A graph that your code builds stays on the main thread, because your code can change its nodes at any time. So does
  an asset with a source or an effect of your own.
- Firefox before 113, Safari before 16.4 and a browser that refuses the sample rate of the voice also use the main
  thread.
- Call `TryPrepare` while the game loads. The first voice downloads the renderer, which is 0.6 MB. `StartLive`
  waits for it. If the download fails or takes over 10 seconds, the voice renders on the main thread.
- A build holds the renderer in `StreamingAssets/DxAudio`, with the licenses of the code in it. Keep that folder
  with your build.
- On the main thread, keep the render chunk at 1024 frames or less, because a parameter change waits for the chunk
  that plays. Watch `UnderrunCount` and `PeakPumpMilliseconds`, or bake long beds at build time.

The tests of this package play a WebGL build in Chromium 161, Firefox 162 and WebKit 27, the engine of Safari. They
check that a voice has no gap, also while the main thread stops for 250 ms, and that no click is above -40 dBFS.
A parameter change on the audio thread sounds within two frames in Chromium and Firefox. WebKit can take about 43 ms.

## Compare a take across platforms

Use the same sample rate, graph, settings, seed and trigger times. Compare the samples before the device
resamples or mixes them. A different speaker or an imported clip with lossy compression can change the sound.

- The cross-platform tests require exact matches for decisions such as take selection and voice priority.
- Floating-point math can change the last bits of a sample. The render tests require the same length and
  finite samples. The maximum absolute difference per sample is `2^-20` (about 0.00000095). A few feedback
  paths use `2^-18` in the Unity Editor only.
- The WebGL test checks both **Tight** and **Open** from the **Drum synthesis** sample. It compares each
  96,000-frame bar at 48 kHz with the editor render, for both the baked clip and the Web Audio bridge.
  Both paths use the `2^-20` limit.

If you need identical file bytes, bake once and distribute the same WAV.

_Snippet compiled in CI._
