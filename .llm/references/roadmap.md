# Roadmap

Use the [open issues](https://github.com/Ambiguous-Interactive/DxAudio/issues) to choose work. This record
connects the original milestones to the implementation, its measurements and the remaining limits.

## 1. Run the Unity suites in CI (delivered)

`Unity Tests` runs EditMode on 6000.5.2f1 for trusted changes that need Unity. For a push to `main`, the
organization classifier can reuse a successful pull request run that covers the merged base and the exact Git tree.
It can also reuse a run on the same branch if only independent files changed since that run and the base is covered.
When it cannot verify the run history, it requests a licensed editor.
The nightly schedule and manual dispatch add 2021.3.45f1. Both editors use the organization build lock.
The central classifier skips independent changes such as site assets under `docs/`. The manual in
`Documentation~/` contains compiled examples, so its changes still run Unity. A failed Unity 6 job fails the
required `Unity CI Success` check. See issues #1, #62, #65 and #342.

## 2. Editor authoring

[Editor tools](../../Documentation~/editor-tools.md) cover the cue and duck inspectors, clip previews and
library validation from [#12](https://github.com/Ambiguous-Interactive/DxAudio/issues/12). Studio brings
take selection, audition, variation, 3D falloff and problems into one window. Authoring and Validate Libraries
remain available. We checked the workflows in the editor. We have no participant timing data.

## 3. Mixer routing

[The routing decision](./product-decisions.md#ducks-compose-in-package-code) compares volume changes and
snapshot transitions for [#13](https://github.com/Ambiguous-Interactive/DxAudio/issues/13). Music ducks
compose on the voices. A library can send its output to an optional mixer group. See the
[mix bus measurements](./dsp-mix-bus.md) for sibling group isolation, crossfades, DSP cost and the difference
between a listener filter and a source filter.

## 4. Runtime diagnostics

For [#14](https://github.com/Ambiguous-Interactive/DxAudio/issues/14), the **Audio Diagnostics** overlay
shows voices, priorities, loop leases, duck holders and drops by reason. Enable it to start sampling.
The **Mix Monitor** in the editor plots voices, both music decks and duck gain. See
[the editor guide](../../Documentation~/editor-tools.md).

## 5. Clip lifetime and loading

[Clip lifetime](./audio-design.md#clip-lifetime) covers destroyed clips and unloaded audio for
[#15](https://github.com/Ambiguous-Interactive/DxAudio/issues/15). The caller owns loading and release.
DxAudio has no required Addressables dependency. For music, the automatic import recommendation uses streaming
from 30 seconds. The [load table](./audio-design.md#clip-load-type) includes first output and frame times
across five loop boundaries on a Windows player. It does not measure latency at the speakers.

## 6. Manual and samples

[The manual](https://ambiguous-interactive.github.io/DxAudio/) builds from
[the Unity guides](../../Documentation~/index.md) for [#16](https://github.com/Ambiguous-Interactive/DxAudio/issues/16).
[ADR 0001](../../docs/adr/0001-docs-stack.md) records the builder choice. The npm archive includes
`Samples~/BasicUsage` and `Samples~/Synthesis`. The manual stays outside the archive.
Run `python3 .github/scripts/package_check.py` to verify the package. Use
[the development guide](../../Documentation~/development.md) to refresh screenshots.

## 7. Synthesis and platform coverage

[The synthesis guide](../../Documentation~/synthesis.md) walks through a source graph, a sequence, a vibe and
a bake. [Procedural synthesis](./procedural-synthesis.md) records the decisions for
[#195](https://github.com/Ambiguous-Interactive/DxAudio/issues/195) and the browser checks for
[#191](https://github.com/Ambiguous-Interactive/DxAudio/issues/191).

- [The hosted matrix](../../.github/workflows/cross-platform-tier-tests.yml) runs on Linux, macOS and Windows,
  each on x64 and ARM64. Tier 1 decisions match exactly. Tier 2 checks sample counts and bounds each
  absolute error by `2^-20`. In the editor the phaser, delay, reverb and drum loop fixtures allow `2^-18`.
  [The fixture catalog](../../Tests/Editor/Core/Dsp/CrossPlatformFixtureCatalog.cs) owns those exceptions.
- [Windows IL2CPP](./il2cpp-allocation-lane.md) runs the same tier tests and allocation probes.
  [Android ARMv7](./android-player-lane.md) checks that the player builds. It provides no device measurements.
- The WebGL lane checks both Drum synthesis presets against native buffers, through the bake and Web Audio
  bridge. The comparison covers the submitted samples, before the browser mixes them for the device.

## Historical baseline

The bootstrap run on Unity 6000.6.7f1 passed 80 Core tests on .NET 9 and 94 EditMode tests. Its warmed
`Play` and keyed `Play` probes each allocated zero bytes in 1,000 calls on Mono. Use the current CI reports for
present coverage. [Unity validation](../../scripts/unity/unity_validation.py) stages the disposable project.
