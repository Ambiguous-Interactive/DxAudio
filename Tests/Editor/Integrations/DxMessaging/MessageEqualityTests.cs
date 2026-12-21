namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using NUnit.Framework;
    using UnityEngine;
    using WallstopStudios.DxAudio.Integration;

    public sealed class MessageEqualityTests
    {
        private const long DuckId = 0x1_0000_0007L;

        // Literal hashes use FNV-1a over little-endian fields, with a length before the UTF-16 units of a string.
        private static void AssertKey<T>(T value, T equal, int expectedHash, params T[] different)
            where T : struct, IEquatable<T>
        {
            Assert.That(value.Equals(equal), Is.True);
            Assert.That(equal.Equals(value), Is.True);
            Assert.That(value.Equals((object)equal), Is.True);
            Assert.That(value.Equals(null), Is.False);
            Assert.That(value.Equals("other type"), Is.False);
            Assert.That(value.GetHashCode(), Is.EqualTo(expectedHash));
            Assert.That(equal.GetHashCode(), Is.EqualTo(expectedHash));
            foreach (T changed in different)
            {
                Assert.That(value.Equals(changed), Is.False);
                Assert.That(changed.Equals(value), Is.False);
                Assert.That(value.Equals((object)changed), Is.False);
            }

            AllocationCounter.AssertNoKeyAllocations(value, expectedHash);
        }

        [Test]
        public void TheEmptyStopRequestAndFactOnlyMatchTheirOwnType()
        {
            MusicStopRequest request = new();
            MusicStoppedMessage fact = new();
            int empty = new DxAudioHashCode().ToHashCode();
            AssertKey(request, new(), empty);
            AssertKey(fact, new(), empty);
            Assert.That(request.Equals((object)fact), Is.False);
            Assert.That(fact.Equals((object)request), Is.False);
        }

        [Test]
        public void PauseAndResumeUseTheRequestedState()
        {
            AssertKey(new AudioPauseRequest(true), new(true), 67918732, new AudioPauseRequest(false));
            AssertKey(new AudioPauseRequest(), new(false), 84696351, new AudioPauseRequest(true));
        }

        [Test]
        public void ContextsCompareOrdinalTextAndDistinguishNullFromEmpty()
        {
            string copy = new("town".ToCharArray());
            AssertKey(new MusicPlayContextRequest("town"), new(copy), 2074960571, new("Town"), new("town\0"), new(null));
            AssertKey(new MusicPlayContextRequest(), new(null), -485093455, new MusicPlayContextRequest(string.Empty));
        }

        [Test]
        public void MissingObjectsMatchExplicitNulls()
        {
            AssertKey(new MusicDuckRequest(), new(null, null), -1679724187);
            AssertKey(new MusicDuckStartedMessage(), new(0, null), -499359051);
            AssertKey(new MusicTrackChangedMessage(), new(null), 1268118805);
        }

        [Test]
        public void DuckMessagesCompareBothHalvesOfTheIdAndTheDuckReference()
        {
            using MadeObjects made = new();
            MusicDuck duck = made.Track(ScriptableObject.CreateInstance<MusicDuck>());
            MusicDuck other = made.Track(ScriptableObject.CreateInstance<MusicDuck>());
            MusicDuckStartedMessage started = new(DuckId, duck);
            DxAudioHashCode hash = new();
            hash.Add(DuckId);
            hash.AddReference(duck);

            AssertKey(new MusicUnduckRequest(DuckId), new(DuckId), -739667181, new(7), new(DuckId + 1));
            AssertKey(started, new(DuckId, duck), hash.ToHashCode(), new(7, duck), new(DuckId + 1, duck), new(DuckId, other));

            made.DestroyNow(duck);
            Assert.That(started.Equals(new MusicDuckStartedMessage(DuckId, null)), Is.False);
            Assert.That(started.GetHashCode(), Is.EqualTo(hash.ToHashCode()));
        }

        [Test]
        public void ADuckRequestKeepsBothIdentitiesAfterTheHolderAndDuckAreDestroyed()
        {
            using MadeObjects made = new();
            MusicDuck duck = made.Track(ScriptableObject.CreateInstance<MusicDuck>());
            MusicDuck other = made.Track(ScriptableObject.CreateInstance<MusicDuck>());
            GameObject holder = made.Track(new GameObject("speaker"));
            MusicDuckRequest request = new(duck, holder);
            DxAudioHashCode hash = new();
            hash.AddReference(duck);
            hash.AddReference(holder);
            Dictionary<MusicDuckRequest, long> holds = new() { [request] = DuckId };

            AssertKey(request, new(duck, holder), hash.ToHashCode(), new(other, holder), new(duck, other), new(duck));
            Assert.That(new MusicDuckRequest(duck).Equals(new MusicDuckRequest(duck, null)), Is.True);

            made.DestroyNow(holder);
            Assert.That(request.Equals(new MusicDuckRequest(duck)), Is.False);
            made.DestroyNow(duck);
            Assert.That(request.Equals(new MusicDuckRequest(null, holder)), Is.False);
            Assert.That(holds.TryGetValue(new MusicDuckRequest(duck, holder), out long id), Is.True);
            Assert.That(id, Is.EqualTo(DuckId));
        }

        [Test]
        public void ATrackChangeKeepsTheSelectedTrackIdentityAfterDestruction()
        {
            using MadeObjects made = new();
            MusicTrack track = made.Track(ScriptableObject.CreateInstance<MusicTrack>());
            MusicTrack other = made.Track(ScriptableObject.CreateInstance<MusicTrack>());
            MusicTrackChangedMessage changed = new(track);
            DxAudioHashCode hash = new();
            hash.AddReference(track);

            AssertKey(changed, new(track), hash.ToHashCode(), new(other), new());

            made.DestroyNow(track);
            Assert.That(changed.Equals(new MusicTrackChangedMessage()), Is.False);
            Assert.That(changed.GetHashCode(), Is.EqualTo(hash.ToHashCode()));
        }
    }
}
