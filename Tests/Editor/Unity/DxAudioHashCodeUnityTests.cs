namespace WallstopStudios.DxAudio.Tests.Editor
{
    using NUnit.Framework;
    using UnityEngine;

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
    }
}
