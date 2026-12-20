# DxAudio

<picture>
  <source media="(prefers-color-scheme: light)" srcset="https://raw.githubusercontent.com/Ambiguous-Interactive/DxAudio/main/docs/images/brand/dxaudio-banner-light.svg">
  <img src="https://raw.githubusercontent.com/Ambiguous-Interactive/DxAudio/main/docs/images/brand/dxaudio-banner.svg" alt="DxAudio. Cue assets, pooled voices and music ducks." width="800" height="200">
</picture>

[![Documentation](https://img.shields.io/badge/docs-manual-12705F)](https://ambiguous-interactive.github.io/DxAudio/)
[![Unity 2021.3 or newer](https://img.shields.io/badge/Unity-2021.3%2B-12705F)](https://ambiguous-interactive.github.io/DxAudio/install/)
[![npm package version](https://img.shields.io/npm/v/com.wallstop-studios.dxaudio?color=12705F)](https://ambiguous-interactive.github.io/DxAudio/install/#from-npm)
[![OpenUPM package version](https://img.shields.io/npm/v/com.wallstop-studios.dxaudio?registry_uri=https%3A%2F%2Fpackage.openupm.com&label=OpenUPM&color=12705F)](https://ambiguous-interactive.github.io/DxAudio/install/#from-openupm)
[![MIT No Attribution license](https://img.shields.io/badge/license-MIT--0-12705F)](LICENSE.md)

Data-driven sound effects and music for Unity, with no package dependencies.

[Docs](https://ambiguous-interactive.github.io/DxAudio/) |
[Quickstart](https://ambiguous-interactive.github.io/DxAudio/quickstart/) |
[Editor tools](https://ambiguous-interactive.github.io/DxAudio/editor-tools/) |
[Changelog](CHANGELOG.md) |
[Samples](https://ambiguous-interactive.github.io/DxAudio/manual/#getting-started)

## 30-second tour

Give your players a cue keyed `door` and a music track with the context `level-1`. Assign a `MusicDuck` for dialogue.

<!-- snippet: unity members -->

```csharp
[SerializeField] private SfxPlayer _sfx;
[SerializeField] private MusicPlayer _music;
[SerializeField] private MusicDuck _dialogueDuck;
private MusicDuckLease _dialogue;

public void OpenDoor() => _sfx.Play("door");
public void EnterLevel() => _music.PlayContext("level-1");
public void BeginDialogue() => _dialogue = _music.Duck(_dialogueDuck, holder: this);
public void EndDialogue() => _music.Release(_dialogue);
```

The [quickstart](https://ambiguous-interactive.github.io/DxAudio/quickstart/) shows how to create the assets and set up the scene.

## Install

DxAudio supports Unity 2021.3 and newer.

<details open>
<summary>OpenUPM</summary>

Run this command with the [OpenUPM CLI](https://openupm.com/docs/getting-started-cli.html).

```bash
openupm add com.wallstop-studios.dxaudio
```

</details>

<details>
<summary>npm registry</summary>

Add the registry and package to `Packages/manifest.json`.

```json
{
    "scopedRegistries": [
        {
            "name": "npmjs",
            "url": "https://registry.npmjs.org",
            "scopes": ["com.wallstop-studios"]
        }
    ],
    "dependencies": {
        "com.wallstop-studios.dxaudio": "0.7.0"
    }
}
```

</details>

<details>
<summary>Git URL</summary>

In Unity Package Manager, choose **+ > Add package from git URL**.

```text
https://github.com/Ambiguous-Interactive/DxAudio.git#v0.7.0
```

</details>

<details>
<summary>Tarball</summary>

Download the package tarball from [Releases](https://github.com/Ambiguous-Interactive/DxAudio/releases).
In Unity Package Manager, choose **+ > Add package from tarball**.

</details>

See the [install guide](https://ambiguous-interactive.github.io/DxAudio/install/) for registry setup and sample availability.

## What you get

- **Cues.** Tune takes, pitch jitter, rate limits, priorities and 3D falloff in assets.
- **[Synthesis](https://ambiguous-interactive.github.io/DxAudio/synthesis/).** Build sounds from sources, sequence a rhythm and bake the takes you like.
- **Voices.** Play from a fixed pool without allocating. Higher-priority cues can replace one-shots, and loops keep their voices.
- **Music.** Crossfade between contexts and play temporary overrides.
- **Ducks.** Lower and filter music for dialogue, menus and cutscenes. Active ducks compose.

## Editor tools

Open **Tools > Wallstop Studios > DxAudio > Studio** to compare takes, edit cues and check your library.
Choose **Authoring** from the same menu to edit and audition DSP graphs.

| Studio                                                                                                                                                                                                                                                                           | DSP graph                                                                                                                                                                                                              |
| -------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| [![Studio with five footstep takes, variation controls and library problems](https://raw.githubusercontent.com/Ambiguous-Interactive/DxAudio/main/Documentation~/images/cue-authoring.png)](https://ambiguous-interactive.github.io/DxAudio/editor-tools/#check-a-cue-in-studio) | [![Graph with parallel audio routes](https://raw.githubusercontent.com/Ambiguous-Interactive/DxAudio/main/Documentation~/images/dsp-graph.png)](https://ambiguous-interactive.github.io/DxAudio/effects/#a-node-graph) |

## Documentation

| I want to...                       | Go to                                                                                                                       |
| ---------------------------------- | --------------------------------------------------------------------------------------------------------------------------- |
| Hear my first sound                | [Getting Started / Quickstart](https://ambiguous-interactive.github.io/DxAudio/quickstart/)                                 |
| Duck music under dialogue          | [Guides / Ducks](https://ambiguous-interactive.github.io/DxAudio/ducks/)                                                    |
| Understand why a voice gets stolen | [Concepts / Voice pool](https://ambiguous-interactive.github.io/DxAudio/cues/#how-a-voice-is-chosen)                        |
| See active voices and ducks        | [Editor Tools / Play Mode diagnostics](https://ambiguous-interactive.github.io/DxAudio/editor-tools/#play-mode-diagnostics) |
| Look up a field or message         | [Reference](https://ambiguous-interactive.github.io/DxAudio/manual/#reference)                                              |
| Fix a sound that did not play      | [Troubleshooting](https://ambiguous-interactive.github.io/DxAudio/troubleshooting/)                                         |

Part of the Dx family. [DxMessaging](https://github.com/Ambiguous-Interactive/DxMessaging) |
[DxVisualizer](https://github.com/Ambiguous-Interactive/DxVisualizer) |
[DxTerminal](https://github.com/Ambiguous-Interactive/DxTerminal)

[MIT No Attribution](LICENSE.md). Extracted from [Isho Boy](https://github.com/Ambiguous-Interactive)'s audio system.

_Snippet compiled in CI._
