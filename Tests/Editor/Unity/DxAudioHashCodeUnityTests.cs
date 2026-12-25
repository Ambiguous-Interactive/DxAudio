namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using UnityEngine;
    using WallstopStudios.DxAudio.Editor;
    using static WallstopStudios.DxAudio.Editor.DxAudioValidation;

    /// <summary>The hash code builder with Unity objects, and the fixed hashes it gives released types (#490).</summary>
    public sealed class DxAudioHashCodeUnityTests
    {
        [Test]
        public void ADestroyedObjectHashesLikeNullAndKeepsItsIdentityHash()
        {
            using MadeObjects made = new();
            GameObject target = made.Track(new GameObject("target"));
            DxAudioHashCode live = new();
            live.Add(target);
            DxAudioHashCode own = new();
            own.Add(target.GetHashCode());
            DxAudioHashCode identityBefore = new();
            identityBefore.AddReference(target);
            made.DestroyNow(target);
            DxAudioHashCode destroyed = new();
            destroyed.Add(target);
            DxAudioHashCode missing = new();
            missing.Add((GameObject)null);
            DxAudioHashCode identityAfter = new();
            identityAfter.AddReference(target);

            Assert.That(live.ToHashCode(), Is.EqualTo(own.ToHashCode()), "a live object adds its own hash code");
            Assert.That(target == null, Is.True, "Unity's == treats the destroyed object as null");
            Assert.That(destroyed.ToHashCode(), Is.EqualTo(missing.ToHashCode()), "so a destroyed object must hash like null");
            Assert.That(identityAfter.ToHashCode(), Is.EqualTo(identityBefore.ToHashCode()), "a key compared by reference keeps its hash, so it can still be found");
        }

        [Test]
        public void RenderKnobsHashToTheSameValueInEveryRun()
        {
            // FNV-1a 32 over each string's length and UTF-16 code units, then each value's single-precision bits.
            Assert.That(new SfxRenderKnob(new("osc", "frequency"), 440f).GetHashCode(), Is.EqualTo(-1947213319));
            Assert.That(new SfxRenderKnobRange(new("osc", "frequency"), 220f, 880f).GetHashCode(), Is.EqualTo(876469945));
        }

        [Test]
        public void CueOptionsKeepTheReleasedVariationHashAndDetectAChangedBound()
        {
            SfxVariation variation = new(true, -120f, 180f, -6f, -1f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 500f,
                MaximumLowPassHertz = 16_000f,
            };
            SfxCueOptions original = SfxCueOptions.Default.WithVariation(in variation);
            Assert.That(original.GetHashCode(), Is.EqualTo(-1381559110), "the 0.7.0 cue options hash");

            variation.MaximumLowPassHertz = 18_000f;
            SfxCueOptions changed = original.WithVariation(in variation);
            Assert.That(original.Equals(changed), Is.False);
            Assert.That(original.GetHashCode(), Is.Not.EqualTo(changed.GetHashCode()));
        }

        [Test]
        public void EditorValuesWithoutObjectReferencesHashToTheSameValueInEveryRun()
        {
            DspEqCurveFit.Band band = new(440f, 1.5f, -6f);
            SharedSilence silence = new(Rule.NoPlayableTake, "asset", 0x100000001L, "Muted");
            Finding finding = new(Rule.NoPlayableTake, null, "No take", 1, 2, 3);
            DspAssetBaker.WebClipSwap swap = new("Assets/Step.asset", 3, null);

            Assert.That(band.GetHashCode(), Is.EqualTo(-1248774851));
            Assert.That(silence.GetHashCode(), Is.EqualTo(921083341));
            Assert.That(finding.GetHashCode(), Is.EqualTo(844986053));
            Assert.That(swap.GetHashCode(), Is.EqualTo(-1302103681));
        }

        [Test]
        public void ADeletedClipMatchesNullInASwapButKeepsItsIdentityInAFinding()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("step", 400, 1, 8_000, false));
            DspAssetBaker.WebClipSwap swap = new("Assets/Step.asset", 3, clip);
            DspAssetBaker.WebClipSwap missing = new(swap.CueAssetPath, swap.VariantIndex, null);
            Finding finding = new(Rule.ClipLoadType, clip, "Load type");
            int identity = finding.GetHashCode();

            made.DestroyNow(clip);

            Assert.That(swap.Equals(missing), Is.True);
            Assert.That(swap.GetHashCode(), Is.EqualTo(missing.GetHashCode()));
            Assert.That(finding.Equals(new Finding(finding.Rule, null, finding.Message)), Is.False);
            Assert.That(finding.GetHashCode(), Is.EqualTo(identity));
        }

        [Test]
        public void CueAuditionDetectsEditsToTheChainAndANestedGraph()
        {
            using MadeObjects made = new();
            DspChainAsset chain = made.Track(DspChainAsset.Create(new()));
            DspChainAsset nested = made.Track(DspChainAsset.Create(new()));
            DspGraphAsset module = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { new DspGraphNode("fx", nested) },
                        InputNode = "fx",
                        OutputNode = "fx",
                    }
                )
            );
            DspGraphAsset graph = made.Track(
                DspGraphAsset.Create(
                    new DspGraphOptions
                    {
                        Nodes = new[] { DspGraphNode.ForModule("rack", module) },
                        InputNode = "rack",
                        OutputNode = "rack",
                    }
                )
            );
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions { Chain = chain, Graph = graph }));
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(cue);
            int original = panel.ContentHash();
            DspDistortionAsset effect = made.Track(DspDistortionAsset.Create(DspDistortionOptions.Default));

            Assert.That(new DspChainEdits(chain).TryInsert(0, effect, out string error), Is.True, error);
            int withChain = panel.ContentHash();
            Assert.That(withChain, Is.Not.EqualTo(original));
            Assert.That(new DspChainEdits(nested).TryInsert(0, effect, out error), Is.True, error);
            int withModule = panel.ContentHash();
            Assert.That(withModule, Is.Not.EqualTo(withChain));
            Assert.That(panel.ContentHash(), Is.EqualTo(withModule), "each traversal starts with an empty visited set");
        }
    }
}
