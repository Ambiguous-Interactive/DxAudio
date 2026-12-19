namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using UnityEditor;
    using UnityEditor.UIElements;
    using UnityEngine;
    using UnityEngine.UIElements;
    using WallstopStudios.DxAudio.Editor;

    public sealed class StudioVariationTests
    {
        [Test]
        public void ARangeEditIsUndoableAndKeepsTheOtherVariationFields()
        {
            using MadeObjects made = new();
            SfxVariation initial = new(true, -110f, 90f, -8f, -2f)
            {
                UseShuffle = true,
                UseLowPass = true,
                MinimumLowPassHertz = 600f,
                MaximumLowPassHertz = 9000f,
            };
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions
                    {
                        Variation = initial,
                        Priority = SfxPriority.High,
                        MinimumIntervalSeconds = 0.2f,
                    }
                )
            );
            StudioVariation panel = new(cue);
            Assert.That(panel.Q<MinMaxSlider>("studio-pitch").value, Is.EqualTo(new Vector2(-110f, 90f)));
            Assert.That(panel.Q<MinMaxSlider>("studio-level").value, Is.EqualTo(new Vector2(-8f, -2f)));
            Assert.That(panel.Q<PropertyField>("studio-priority").bindingPath, Is.EqualTo("_priority"));
            Assert.That(panel.Q<PropertyField>("studio-gap").bindingPath, Is.EqualTo("_minimumIntervalSeconds"));

            Undo.IncrementCurrentGroup();
            panel.SetRange(false, new Vector2(-6f, -1f));
            Undo.FlushUndoRecordObjects();
            SfxVariation changed = initial;
            changed.MinimumAttenuationDecibels = -6f;
            changed.MaximumAttenuationDecibels = -1f;
            Assert.That(cue.Variation, Is.EqualTo(changed));
            Assert.That(cue.Priority, Is.EqualTo(SfxPriority.High));
            Assert.That(cue.MinimumIntervalSeconds, Is.EqualTo(0.2f));

            Undo.PerformUndo();
            Assert.That(cue.Variation, Is.EqualTo(initial));
            panel.Refresh();
            Assert.That(panel.Q<MinMaxSlider>("studio-level").value, Is.EqualTo(new Vector2(-8f, -2f)));
        }

        [Test]
        public void PitchEditsKeepTheLegacyJitterAndRespectTheRuntimeLimits()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions { PitchJitter = 0.25f }));
            StudioVariation panel = new(cue);
            Assert.That(panel.Q<MinMaxSlider>("studio-pitch").style.display.value, Is.EqualTo(DisplayStyle.None));
            panel.SetRange(true, new Vector2(-1300f, 150f));
            Assert.That(cue.Variation.UsePitchCents, Is.True);
            Assert.That(cue.PitchJitter, Is.EqualTo(0.25f));
            Assert.That(cue.Variation.MinimumPitchCents, Is.EqualTo(-SfxVariation.PitchLimitCents));
            Assert.That(cue.Variation.MaximumPitchCents, Is.EqualTo(150f));
            Assert.That(panel.Q<MinMaxSlider>("studio-pitch").style.display.value, Is.EqualTo(DisplayStyle.Flex));
        }

        [Test]
        public void TypedEndpointsKeepFractionalValuesAndUndoThePair()
        {
            using MadeObjects made = new();
            SfxVariation initial = new(false, -110f, 90f, -8f, -2f) { UseShuffle = true };
            SfxCue cue = made.Track(
                SfxCue.Create(
                    new SfxCueOptions
                    {
                        Variation = initial,
                        Volume = 0.5f,
                        PitchJitter = 0.125f,
                    }
                )
            );
            StudioVariation panel = new(cue);
            FloatField low = panel.Q<FloatField>("studio-level-min");
            FloatField high = panel.Q<FloatField>("studio-level-max");
            Assert.That(low.isDelayed, Is.True);
            Assert.That(high.isDelayed, Is.True);
            Assert.That(panel.Q<Label>("studio-pitch-summary").text, Is.EqualTo($"Pitch multiplier {cue.PitchFor(0f):0.####} to {cue.PitchFor(1f):0.####}"));
            Undo.IncrementCurrentGroup();
            panel.SetEndpoint(false, true, -6.125f);
            panel.SetEndpoint(false, false, -1.75f);
            panel.SetEndpoint(false, true, float.NaN);
            Assert.That(low.value, Is.EqualTo(-6.125f));
            Assert.That(high.value, Is.EqualTo(-1.75f));
            Assert.That(panel.Q<MinMaxSlider>("studio-level").value, Is.EqualTo(new Vector2(-6.125f, -1.75f)));
            Assert.That(cue.Variation.MinimumAttenuationDecibels, Is.EqualTo(low.value));
            Assert.That(cue.Variation.MaximumAttenuationDecibels, Is.EqualTo(high.value));
            float bottom = 0.5f * AudioMath.DecibelsToLinear(-6.125f);
            float top = 0.5f * AudioMath.DecibelsToLinear(-1.75f);
            Assert.That(panel.Q<Label>("studio-volume-summary").text, Is.EqualTo($"Cue gain {bottom:0.####} to {top:0.####}"));
            panel.SetEndpoint(true, false, 77.5f);
            Assert.That(cue.Variation.UsePitchCents, Is.True);
            Assert.That(cue.PitchJitter, Is.EqualTo(0.125f));
            Assert.That(cue.Variation.UseShuffle, Is.True);
            Assert.That(panel.Q<FloatField>("studio-pitch-max").value, Is.EqualTo(77.5f));
            Assert.That(panel.Q<Label>("studio-pitch-summary").text, Is.EqualTo($"Pitch multiplier {cue.PitchFor(0f):0.####} to {cue.PitchFor(1f):0.####}"));
            panel.SetEndpoint(true, true, 900f);
            Assert.That(panel.Q<FloatField>("studio-pitch-min").value, Is.EqualTo(77.5f));
            Assert.That(cue.Variation.MaximumPitchCents, Is.EqualTo(77.5f));
            Undo.FlushUndoRecordObjects();
            Undo.PerformUndo();
            Assert.That(cue.Variation, Is.EqualTo(initial));
            panel.Refresh();
            Assert.That(low.value, Is.EqualTo(-8f));
            Assert.That(high.value, Is.EqualTo(-2f));
        }

        [Test]
        public void TypingOneBoundPreservesAnEditMadeBeforeTheNextRefresh()
        {
            using MadeObjects made = new();
            SfxCue cue = made.Track(SfxCue.Create(new SfxCueOptions { Variation = new SfxVariation(true, -120f, 70f, -10f, -1f) }));
            StudioVariation panel = new(cue);
            SerializedObject other = new(cue);
            other.FindProperty("_variation.MaximumAttenuationDecibels").floatValue = -2.5f;
            other.FindProperty("_variation.MinimumPitchCents").floatValue = -175.25f;
            other.ApplyModifiedProperties();
            panel.SetEndpoint(false, true, -7.625f);
            Assert.That(cue.Variation.MaximumAttenuationDecibels, Is.EqualTo(-2.5f));
            Assert.That(panel.Q<FloatField>("studio-level-max").value, Is.EqualTo(-2.5f));
            other.Update();
            other.FindProperty("_variation.MinimumPitchCents").floatValue = -177.25f;
            other.ApplyModifiedProperties();
            panel.SetEndpoint(true, false, 74f);
            Assert.That(cue.Variation.MinimumPitchCents, Is.EqualTo(-177.25f));
            Assert.That(panel.Q<FloatField>("studio-pitch-min").value, Is.EqualTo(-177.25f));
            Assert.That(cue.Variation.MinimumAttenuationDecibels, Is.EqualTo(-7.625f));
        }

        [TestCase(0f, 1f)]
        [TestCase(2f, 1f)]
        [TestCase(10f, 0.5f)]
        [TestCase(18f, 0f)]
        [TestCase(30f, 0f)]
        public void TheSpatialCurveMatchesLinearRolloff(float distance, float expected)
        {
            Assert.That(StudioVariation.SpatialGain(2f, 18f, distance), Is.EqualTo(expected));
        }

        [Test]
        public void FlatAndZeroWidthRangesDoNotClaimASlope()
        {
            using MadeObjects made = new();
            SfxCue flat = made.Track(SfxCue.Create(new SfxCueOptions()));
            Assert.That(new StudioVariation(flat).Q<Label>("studio-distance").text, Does.Contain("2D"));
            SfxCue step = made.Track(
                SfxCue.Create(
                    new SfxCueOptions
                    {
                        SpatialBlend = 1f,
                        FalloffStartUnits = 3f,
                        FalloffEndUnits = 1f,
                    }
                )
            );
            Assert.That(new StudioVariation(step).Q<Label>("studio-distance").text, Does.Contain("greater"));
            Assert.That(StudioVariation.SpatialGain(3f, 3f, 3f), Is.EqualTo(1f));
            Assert.That(StudioVariation.SpatialGain(3f, 3f, 4f), Is.Zero);
        }
    }
}
