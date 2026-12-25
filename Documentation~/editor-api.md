---
doc_type: how-to
---

# Script the editor

Use the public editor API from a project tool, a batch job or a coding agent. Place scripts in `Assets/Editor`.
If you use an assembly definition, restrict it to the Editor and reference `WallstopStudios.DxAudio` and
`WallstopStudios.DxAudio.Editor`. Run these calls on the editor thread.

| Task                                            | Where to run it    | What changes                      |
| ----------------------------------------------- | ------------------ | --------------------------------- |
| [Report WebGL findings](#report-webgl-findings) | Batch or Editor    | Writes log entries                |
| [Edit a cue](#edit-a-cue)                       | Batch or Editor    | Applies one draft to the cue      |
| [Save a chain](#save-a-chain)                   | Batch or Editor    | Creates a unique chain asset      |
| [Change a graph](#change-a-graph)               | Batch or Editor    | Edits the graph asset             |
| [Check a smaller EQ](#check-a-smaller-eq)       | Batch or Editor    | Measures a fit in memory          |
| [Compare takes](#compare-takes)                 | Interactive Editor | Changes preview state             |
| [Read a capture](#read-a-capture)               | Play Mode          | Pauses monitor history for export |

## Report WebGL findings

Save this as `Assets/Editor/CueAudit.cs`. Add `-batchmode -quit -executeMethod CueAudit.CheckWeb` to your
Unity command. Each log entry beginning with `DXAUDIO` and a space carries one JSON object. The check covers cues
found by Unity's asset search under Assets, including cues outside libraries. It leaves the active build target alone.

<!-- snippet: editor file -->

```csharp
using UnityEditor;
using UnityEngine;
using WallstopStudios.DxAudio;
using WallstopStudios.DxAudio.Editor;

public static class CueAudit
{
    [System.Serializable]
    private sealed class Row
    {
        public string rule, guid, localId, field, message;
        public int slot, node, edge;
        public bool blocks;
    }

    public static void CheckWeb()
    {
        string[] folders = { "Assets" };
        foreach (string id in AssetDatabase.FindAssets("t:SfxCue", folders))
        {
            string path = AssetDatabase.GUIDToAssetPath(id);
            foreach (var asset in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (asset is SfxCue cue)
                {
                    Report(cue);
                }
            }
        }
    }

    private static void Report(SfxCue cue)
    {
        foreach (var item in DxAudioValidation.FindAsset(cue, BuildTarget.WebGL))
        {
            string guid = "";
            long local = 0;
            bool saved = item.Asset != null
                && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(
                    item.Asset, out guid, out local);
            var row = new Row
            {
                rule = DxAudioValidation.Id(item.Rule),
                guid = saved ? guid : "",
                localId = saved
                    ? local.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    : "",
                field = item.PropertyPath,
                slot = item.Slot,
                node = item.Node,
                edge = item.Edge,
                message = item.Message,
                blocks = item.BlocksValidation
            };
            Debug.Log("DXAUDIO " + JsonUtility.ToJson(row));
        }
    }
}
```

Use the rule ID and the reported asset's GUID and local ID to group results. Two cues can point to the same
broken graph. The local ID travels as text to preserve all 64 bits. An empty field means no single property
applies. Slot, node and edge indices start at zero. A value of -1 means the index is absent.

This example reports findings. To fail a build on library errors, run
[ValidateProjectLibraries](editor-tools.md#check-a-cue-from-code). Use `BlocksValidation` for that decision.
`IsVisible` also accounts for personal silences. To investigate a dropped request, call
`DxAudioValidation.TryFromDrop(cue, reason, out var finding)` and check the return value before reading it.

A shared exception changes project validation. Use `finding.TrySilence(reason)` only with a reason for
that rule and asset. To remove it, match the rule, GUID and local ID in `DxAudioValidation.GetSharedSilences()`
and call `TryRestore()` on the matching entry.

To follow a finding in Studio, open `DxAudioStudio.Open()` and select the cue in its library.
Set `ShowInfo` or `ShowSilenced` to include those rows without changing validation settings.
`DisplayedFindings` is a live list in panel order. It can include other cues in the library.
After an external edit, call `RefreshProblems()` and choose a row from the updated list.
`TryRevealFinding(finding)` opens the same target as **Fix** and returns false for a hidden or missing row.
Revealing another cue changes the list, so finish the search before opening the target.

## Edit a cue

Start with a saved `SfxCue cue`. For the remaining snippets import the same namespaces as the audit.
This draft puts the listener halfway through the linear falloff at five units. The gain should be 0.5
before spatial blending. The **Subtle** preset changes pitch and level ranges and keeps shuffle and low-pass settings.

<!-- snippet: editor statements SfxCue cue -->

```csharp
var draft = new SfxCueEdit(cue)
{
    SpatialBlend = 1f,
    FalloffStartUnits = 2f,
    FalloffEndUnits = 8f
};
if (!draft.TryApplyPreset(SfxCueEdit.Preset.Subtle)
    || !draft.TryGetSpatialGain(5f, out float gain)
    || !Mathf.Approximately(gain, 0.5f))
{
    return;
}

if (!draft.TryApply(out string error))
{
    Debug.LogError(error, cue);
}
```

Change `draft.Takes` or call `draft.SetLowPass(true)` before applying. A failed apply leaves the cue alone.
If it changed under the draft, read a fresh draft and review the edit again. A successful apply uses the
current Undo group. Save the asset separately when ready.

For a new cue, `SfxCueCreation.Build(clips, key)` balances unique clips in asset order and enables shuffle for
multiple takes. It returns null for an empty selection. Save the returned cue or destroy it when done.
To check the inputs in their original order, call `SfxCueClipDefaults.AttenuationsFor(clips, out var statuses)`.
Check each status alongside its gain. A clip with `UnsupportedImport` can have zero attenuation without a measurement.

## Save a chain

Start with a saved effect such as a compressor. This creates a chain that points to the original effect.
It writes a new file under `Assets` on each run. To update the same chain later, keep the logged path
and load it with `AssetDatabase.LoadAssetAtPath<DspChainAsset>(path)`.

<!-- snippet: editor statements DspEffectAsset effect -->

```csharp
if (effect == null || !AssetDatabase.Contains(effect))
{
    throw new System.ArgumentException("Choose a saved effect.", nameof(effect));
}

string path = AssetDatabase.GenerateUniqueAssetPath("Assets/Voice.asset");
var chain = DspChainAsset.Create(new[] { effect });
try
{
    AssetDatabase.CreateAsset(chain, path);
    if (!AssetDatabase.Contains(chain))
    {
        throw new System.InvalidOperationException($"Could not save {path}.");
    }

    Debug.Log(path, chain);
}
finally
{
    if (chain != null && !AssetDatabase.Contains(chain))
    {
        Object.DestroyImmediate(chain);
    }
}
```

For a blank asset, use `ScriptableObject.CreateInstance<T>()` with the type you would choose in
**Authoring**, such as `DspGraphAsset` or `MusicLibrary`. A tool can also edit it in memory.
Call `DxAudioAuthoringWindow.ShowAsset(chain)` to inspect the result in an interactive session.

## Change a graph

Given a `DspGraphAsset graph`, a zero-based audio edge index `edge` and a `DspChainAsset chain`, insert a
new stage on the wire. The position uses graph coordinates.

<!-- snippet: editor statements DspGraphAsset graph, int edge, DspChainAsset chain -->

```csharp
var edits = new DspGraphEdits(graph);
string name = edits.NextName("FX");
if (!edits.TryInsert(edge, name, chain, new Vector2(120f, 0f), out string error))
{
    Debug.LogError(error, graph);
}
```

For modulation, pass `DspGraphEdge.ForModulation(source, new(target, key))` to `TryConnect`.
Use `TrySetModuleKnob(index, name, null, out error)` to clear an override. To change the order of
effects inside a chain, use `new DspChainEdits(chain)` and call `TryMove`. Check each result before the
next edit. Resolve node names again after structural changes.

In Play Mode, `DspChainMeter.Read(chain)` returns the strongest gain reduction in decibels for each
slot. It checks sounding voices, their bus passes and active mix buses. A null result means no live
chain matches. If you reorder effects, a voice prepared with the old order drops out of the readings.
It can still be playing. Empty slots read zero. For repeated reads, cache the hosts and mix buses and
call `DspChainMeter.TryRead(chain, hosts, buses, levels)` with an array of at least `chain.Count` floats.
Use the values only when the call succeeds.

## Check a smaller EQ

For a chain with a saved EQ drawing, try a limit of three Bell filters. `TryRead` measures the active
generated filters at the saved rate and excludes manual effects.

<!-- snippet: editor statements DspChainAsset chain -->

```csharp
if (!DspEqCurveFit.TryRead(chain, out var current, out string error)
    || !DspEqCurveFit.TryFit(current.TargetDecibels, current.SampleRate,
        3, out var fit, out error))
{
    Debug.LogError(error, chain);
    return;
}

Debug.Log($"RMS error in dB {current.RmsErrorDecibels} to {fit.RmsErrorDecibels}");
Debug.Log($"Largest error in dB {fit.MaximumErrorDecibels}");
```

Inspect `fit.PreviewDecibels` with `fit.GetPreviewFrequencyHz(i)` to locate peaks. If the fit meets your
error budget, call `fit.TryApplyTo(chain, out error)` or save a separate chain with
`fit.TrySaveAs(path, out var copy, out error)`. Check the return value before using the result.

## Compare takes

Use `new DxAudioStudio()` for a temporary bank or `DxAudioStudio.Open()` for the visible Studio.
Load the bank and call `TrySelect(cue, bank)` to choose the right output when several banks share a cue.
Call `TrySelectTake(index)` before playing. Read `Output` and `Waveform` for the selection. Set
`CueSettingsExpanded` to open or close the cue settings. Filtering keeps playback if the same row
still matches. Selecting that row or take again also keeps playback. To play it again, call `Play()`.
Use `Load` to refresh edited assets. It stops the current preview.
See [the bank preview](editor-tools.md#preview-a-temporary-bank-from-code) for playback and cleanup.

To compare the same seed across edits, start a preview with a saved cue and keep the returned panel.

<!-- snippet: editor members -->

```csharp
public static DspAuditionPanel Capture(SfxCue cue)
{
    var window = DxAudioAuthoringWindow.ShowAsset(cue);
    var panel = window.Audition;
    panel.Seed = 42;
    panel.ResetSeed();
    if (!panel.CanPlaySeries || !panel.TryCaptureBaseline() || !panel.TryPlay())
    {
        string reason = panel.Status;
        throw new System.InvalidOperationException(string.IsNullOrEmpty(reason) ? "The cue is unavailable." : reason);
    }
    return panel;
}
```

To show a cue's variation controls in the window, call `window.TryShowPlaybackSettings()` after
the inspector loads. The method returns false while the fields are unavailable. Check `CanPlay`,
`CanPlaySeries`, `CanReplay` and `CanPlayComparison` to choose an action without starting audio.
A play attempt can still fail, for example when the output device changes.

`IsPlaying` covers the panel's own playback, including gaps in a series. `CanStop` also covers an
inspector preview of the selected cue. `Stop()` acts like the Stop button. Read `Status` before
stopping if you need to keep a message.

Stop playback between listens. After the edit, call `panel.TryPlayComparison(useBaseline: true)` for the
baseline and pass `false` for the current version. Each plays eight draws from the seed. Use `TryReplay()`
to hear the last take again.
For a graph, open the graph with `ShowAsset` and use the panel's `TrySetGraphNodeSolo` and
`TrySetGraphNodeBypassed` controls. Check `Status` on failure and call `Stop()` when done.

## Read a capture

In Play Mode, select the players with `SelectPlayers(sfx, music)` and the listener bus with
`SelectMaster(bus)`. Check both results. Leave the monitor running while the game plays.
This method samples once and exports the retained history without touching the clipboard.

<!-- snippet: editor members -->

```csharp
public static string Snapshot(DxAudioMixMonitorWindow monitor)
{
    bool paused = monitor.Capture.Paused;
    if (!paused && !monitor.Sample())
    {
        throw new System.InvalidOperationException("Enter Play Mode before taking a snapshot.");
    }

    monitor.SetPaused(true);
    try
    {
        return monitor.ExportJson();
    }
    finally
    {
        monitor.SetPaused(paused);
    }
}
```

Pass `DxAudioMixMonitorWindow.ShowMonitor()` to the method. Pausing freezes history. Resuming starts a
new segment. For a typed read, keep the monitor paused and iterate from zero to `FrameCount - 1` with
`TryGetFrame`. Use `TryGetVoice`, `TryGetDeck` and `TryGetDuckHold` to inspect each frame. Exported
frame indices start at zero. Slot and duck row numbers in JSON start at one, as in the window.
Looping the history moves the cursor without replaying audio.

_Snippet compiled in CI._
