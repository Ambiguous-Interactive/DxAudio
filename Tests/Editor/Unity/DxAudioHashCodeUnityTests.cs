namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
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
            Assert.That(new SfxRenderKnob("osc", "frequency", 440f).GetHashCode(), Is.EqualTo(-1947213319));
            Assert.That(new SfxRenderKnobRange("osc", "frequency", 220f, 880f).GetHashCode(), Is.EqualTo(876469945));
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
            DspChainAsset chain = made.Track(DspChainAsset.Create(null));
            DspChainAsset nested = made.Track(DspChainAsset.Create(null));
            DspGraphAsset module = made.Track(DspGraphAsset.Create(new[] { new DspGraphNode("fx", nested) }, null, "fx", "fx"));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new[] { DspGraphNode.ForModule("rack", module) }, null, "rack", "rack"));
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions { Chain = chain, Graph = graph }));
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(cue);
            int original = panel.ContentHash();
            DspDistortionAsset effect = made.Track(DspDistortionAsset.Create());

            Assert.That(new DspChainEdits(chain).TryInsert(0, effect, out string error), Is.True, error);
            int withChain = panel.ContentHash();
            Assert.That(withChain, Is.Not.EqualTo(original));
            Assert.That(new DspChainEdits(nested).TryInsert(0, effect, out error), Is.True, error);
            int withModule = panel.ContentHash();
            Assert.That(withModule, Is.Not.EqualTo(withChain));
            Assert.That(panel.ContentHash(), Is.EqualTo(withModule), "each traversal starts with an empty visited set");
        }

        [Test]
        public void EditingARecipeKnobInvalidatesTheAuditionComparison()
        {
            using MadeObjects made = new();
            DspNoiseAsset noise = made.Track(DspNoiseAsset.Create());
            DspGraphAsset graph = made.Track(DspGraphAsset.CreateSourceGraph(new[] { DspGraphNode.ForSource("noise", noise) }, null, "noise"));
            SfxRenderRecipe recipe = new(graph, knobs: new[] { new SfxRenderKnob("noise", "gain", 0.25f) });
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions(new[] { SfxVariant.FromRecipe(recipe) })));
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(cue);
            Assert.That(panel.TryCaptureBaseline(), Is.True);
            bool matches = false;
            Action compare = () => matches = panel.CanPlayComparison;
            compare();
            Assert.That(matches, Is.True);
            AllocationCounter.AssertNoAllocations(compare, 10_000, "Comparing a recipe with its audition baseline");

            recipe.KnobsList[0] = new SfxRenderKnob("noise", "gain", 0.5f);

            Assert.That(panel.CanPlayComparison, Is.False);
        }

        [Test]
        public void HashingEditorValuesAndAuditionContentDoesNotAllocate()
        {
            using MadeObjects made = new();
            AudioClip clip = made.Track(AudioClip.Create("step", 400, 1, 8_000, false));
            DspAssetBaker.WebClipSwap swap = new("Assets/Step.asset", 3, clip);
            Finding finding = new(Rule.ClipLoadType, clip, "Load type");
            SharedSilence silence = new(Rule.ClipLoadType, "asset", 3L, "Muted");
            DspEqCurveFit.Band band = new(440f, 1.5f, -6f);
            DspChainAsset chain = made.Track(DspChainAsset.Create(new[] { made.Track(DspDistortionAsset.Create()) }));
            DspGraphAsset graph = made.Track(DspGraphAsset.Create(new[] { new DspGraphNode("fx", chain) }, null, "fx", "fx"));
            DspAuditionPanel panel = new(null, null);
            panel.SetTarget(graph);
            int[] hashes = new int[5];
            Action hash = () =>
            {
                hashes[0] = swap.GetHashCode();
                hashes[1] = finding.GetHashCode();
                hashes[2] = silence.GetHashCode();
                hashes[3] = band.GetHashCode();
                hashes[4] = panel.ContentHash();
            };
            for (int warmup = 0; warmup < 8; ++warmup)
            {
                hash();
            }

            AllocationCounter.AssertNoAllocations(hash, 10_000, "Editor values and graph audition");
            Assert.That(hashes[4], Is.EqualTo(panel.ContentHash()));
        }
    }
}
