namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;
    using Random = System.Random;

    /// <summary>Owns the random streams, take history, and warm synthetic clip cache for one player or audition session.</summary>
    internal sealed class SfxPlaybackResolver
    {
        internal DspWarmClipCache WarmClips => _warmClips;

        internal int HistoryEntryCount => _selection.Count + _bags.Count;

        internal bool ConsumeTakeDrawOnFollow { get; set; }

        private readonly SfxSelection<SelectionKey> _selection = new(SelectionKeyComparer.Instance);
        private readonly Dictionary<SelectionKey, SfxShuffleBag> _bags = new(SelectionKeyComparer.Instance);
        private readonly DspWarmClipCache _warmClips = new();
        private ISfxRandom _takeAndPitch;
        private ISfxRandom _level;
        private ISfxRandom _brightness;

        /// <summary>Whether <paramref name="cue"/> has a playable take at <paramref name="variantIndex"/> in <see cref="SfxCue.Variants"/>.</summary>
        internal static bool TryGetTake(SfxCue cue, int variantIndex, out SfxVariant variant)
        {
            IReadOnlyList<SfxVariant> variants = cue != null ? cue.Variants : null;
            variant = variants != null && 0 <= variantIndex && variantIndex < variants.Count ? variants[variantIndex] : null;
            return variant != null && variant.IsPlayable;
        }

        private static float Draw(ISfxRandom source)
        {
            double draw = source.NextDouble();
            return double.IsNaN(draw) ? 0.5f : (float)draw;
        }

        private static bool TryFindKey<T>(Dictionary<SelectionKey, T>.Enumerator entries, SfxCue cue, out SelectionKey key)
        {
            while (entries.MoveNext())
            {
                SelectionKey candidate = entries.Current.Key;
                if (ReferenceEquals(cue, null) ? candidate.Cue == null : ReferenceEquals(candidate.Cue, cue))
                {
                    key = candidate;
                    return true;
                }
            }

            key = new();
            return false;
        }

        internal void Reset(int seed)
        {
            SetSeed(seed);
            ClearHistory();
        }

        internal void SetSeed(int seed, Func<int, ISfxRandom> factory = null)
        {
            int levelSeed = seed ^ 0x51F0A7;
            ISfxRandom takeAndPitch = factory?.Invoke(seed);
            ISfxRandom level = factory?.Invoke(levelSeed);
            if (takeAndPitch == null || level == null || ReferenceEquals(takeAndPitch, level))
            {
                takeAndPitch = new LegacyRandom(seed);
                level = new LegacyRandom(levelSeed);
            }

            _takeAndPitch = takeAndPitch;
            _level = level;
            _brightness = new LegacyRandom(seed ^ 0x3BE9C9);
        }

        internal bool Warm(SfxCue cue)
        {
            if (cue == null)
            {
                return false;
            }

            IReadOnlyList<SfxVariant> variants = cue.Variants;
            int variantCount = variants.Count;
            if (cue.Variation.UseShuffle)
            {
                BagFor(new SelectionKey(cue)).Reserve(variantCount);
                for (int index = 0; index < variantCount; ++index)
                {
                    SfxVariant candidate = variants[index];
                    if (candidate != null && candidate.IsPlayable)
                    {
                        SelectionKey contextKey = new(cue, candidate.Context);
                        if (!_bags.ContainsKey(contextKey))
                        {
                            BagFor(contextKey).Reserve(cue.PlayableVariantCountFor(candidate.Context));
                        }
                    }
                }
            }

            bool allReady = true;
            for (int index = 0; index < variantCount; ++index)
            {
                SfxVariant variant = variants[index];
                if (variant != null && variant.Clip == null && variant.HasRecipe)
                {
                    if (!variant.Recipe.CanRender || !_warmClips.Warm(variant.Recipe))
                    {
                        allReady = false;
                    }
                }
            }

            return allReady;
        }

        internal void SetClipInUsePredicate(Func<AudioClip, bool> predicate)
        {
            _warmClips.SetClipInUsePredicate(predicate);
        }

        internal void FlushRetiredWarmClips()
        {
            _warmClips.FlushRetiredClips();
        }

        internal void ClearWarmClips(bool deferInUse = false)
        {
            _warmClips.Clear(deferInUse);
            ForgetDestroyedCues();
        }

        // An edit can remove a context from the cue. Find its old keys in the history itself.
        internal void ForgetDestroyedCues(SfxCue cue = null)
        {
            while (TryFindKey(_selection.GetEnumerator(), cue, out SelectionKey selected))
            {
                _selection.Forget(selected);
            }

            while (TryFindKey(_bags.GetEnumerator(), cue, out SelectionKey shuffled))
            {
                _ = _bags.Remove(shuffled);
            }
        }

        internal void ClearHistory(bool releaseBags = false)
        {
            _selection.Clear();
            if (releaseBags)
            {
                _bags.Clear();
                return;
            }

            foreach (SfxShuffleBag bag in _bags.Values)
            {
                bag.Restart();
            }
        }

        internal void ClearShuffleBags()
        {
            _bags.Clear();
        }

        internal bool TryResolve(SfxCue cue, out SfxPlayback play)
        {
            AudioClip pending = null;
            return TryResolve(cue, ref pending, out play);
        }

        internal bool TryResolve(SfxCue cue, ref AudioClip pending, out SfxPlayback play)
        {
            return TryResolve(cue, context: null, ref pending, out play);
        }

        internal bool TryResolve(SfxCue cue, string context, ref AudioClip pending, out SfxPlayback play)
        {
            if (cue == null)
            {
                play = new();
                return false;
            }

            return TryResolve(cue, context, cue.TakeRevision, cue.Variation, cue.PitchJitter, cue.Volume, null, ref pending, out play);
        }

        /// <summary>Resolves the take at <paramref name="variantIndex"/> in <see cref="SfxCue.Variants"/>, with no draw for the take.</summary>
        /// <remarks>The take history and shuffle bags stay as they are, so later draws and followers never see this take.</remarks>
        internal bool TryResolveTake(SfxCue cue, int variantIndex, ref AudioClip pending, out SfxPlayback play)
        {
            if (!TryGetTake(cue, variantIndex, out SfxVariant variant))
            {
                play = new();
                return false;
            }

            return TryPlay(cue, variant, cue.Variation, cue.PitchJitter, cue.Volume * variant.Gain, followed: false, ref pending, out play);
        }

        internal bool TryResolve(SfxCue cue, int takeRevision, SfxVariation variation, float legacyJitter, float cueVolume, float[] takeGains, out SfxPlayback play)
        {
            AudioClip pending = null;
            return TryResolve(cue, context: null, takeRevision, variation, legacyJitter, cueVolume, takeGains, ref pending, out play);
        }

        private bool TryResolve(
            SfxCue cue,
            string context,
            int takeRevision,
            SfxVariation variation,
            float legacyJitter,
            float cueVolume,
            float[] takeGains,
            ref AudioClip pending,
            out SfxPlayback play
        )
        {
            bool filtered = context != null;
            int count = cue == null ? 0 : (filtered ? cue.PlayableVariantCountFor(context) : cue.PlayableVariantCount);
            if (count == 0)
            {
                play = new();
                return false;
            }

            SelectionKey key = filtered ? new SelectionKey(cue, context) : new SelectionKey(cue);
            SfxCue leader = cue.FollowsTakeOf;
            bool followed = false;
            int index = 0;
            if (leader != null)
            {
                SelectionKey leaderKey = filtered ? new SelectionKey(leader, context) : new SelectionKey(leader);
                followed = _selection.TryFollow(key, leaderKey, count, out index);
            }

            float draw = followed ? 0f : Draw(_takeAndPitch);
            if (followed)
            {
                RestartBag(key);
            }
            else if (cue == null)
            {
                play = new();
                return false;
            }
            else if (variation.UseShuffle)
            {
                int previous = _selection.TryGetLast(key, out int last) ? last : -1;
                index = BagFor(key).Next(count, takeRevision, previous, draw);
                _selection.Remember(key, index);
            }
            else
            {
                RestartBag(key);
                if (!_selection.TryNext(key, count, draw, out index))
                {
                    play = new();
                    return false;
                }
            }

            bool found = filtered ? cue.TryGetPlayableVariantFor(context, index, out SfxVariant variant) : cue.TryGetPlayableVariant(index, out variant);
            if (!found)
            {
                play = new();
                return false;
            }

            float baseVolume = cueVolume * (takeGains == null ? variant.Gain : takeGains[index]);
            return TryPlay(cue, variant, variation, legacyJitter, baseVolume, followed, ref pending, out play);
        }

        private bool TryPlay(
            SfxCue cue,
            SfxVariant variant,
            SfxVariation variation,
            float legacyJitter,
            float baseVolume,
            bool followed,
            ref AudioClip pending,
            out SfxPlayback play
        )
        {
            AudioClip clip = variant.Clip;
            if (clip == null)
            {
                if (!variant.HasRecipe || !_warmClips.TryGetOrRender(variant.Recipe, out clip))
                {
                    play = new();
                    return false;
                }

                // A custom draw can evict this take before its voice owns it.
                pending = clip;
            }

            float startSeconds = cue.IsLooping ? 0f : AudioClipStart.Clamped(clip, variant.StartTimeSeconds);
            if (followed && ConsumeTakeDrawOnFollow)
            {
                if (!VoiceClip.CanStart(clip))
                {
                    play = new();
                    return false;
                }
                _ = Draw(_takeAndPitch);
            }

            float pitch = variation.Pitch(legacyJitter, Draw(_takeAndPitch));
            float volume = variation.Volume(baseVolume, Draw(_level), out float decibels);
            float cutoff = variation.UseLowPass ? variation.LowPassHertz(Draw(_brightness)) : 0f;
            play = new SfxPlayback(variant, clip, startSeconds, pitch, baseVolume, volume, decibels, cutoff, followed);
            return true;
        }

        private SfxShuffleBag BagFor(in SelectionKey key)
        {
            if (!_bags.TryGetValue(key, out SfxShuffleBag bag))
            {
                bag = new SfxShuffleBag();
                _bags.Add(key, bag);
            }

            return bag;
        }

        private void RestartBag(in SelectionKey key)
        {
            if (0 < _bags.Count && _bags.TryGetValue(key, out SfxShuffleBag bag))
            {
                bag.Restart();
            }
        }

        private readonly struct SelectionKey : IEquatable<SelectionKey>
        {
            public readonly SfxCue Cue;
            public readonly string Context;
            public readonly bool Filtered;

            public SelectionKey(SfxCue cue)
            {
                Cue = cue;
                Context = null;
                Filtered = false;
            }

            public SelectionKey(SfxCue cue, string context)
            {
                Cue = cue;
                Context = context ?? string.Empty;
                Filtered = true;
            }

            public bool Equals(SelectionKey other)
            {
                return ReferenceEquals(Cue, other.Cue) && Filtered == other.Filtered && string.Equals(Context, other.Context, StringComparison.Ordinal);
            }

            public override bool Equals(object obj)
            {
                return obj is SelectionKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                DxAudioHashCode hash = new();
                hash.AddReference(Cue);
                hash.Add(Filtered);
                hash.Add(Context);
                return hash.ToHashCode();
            }
        }

        private sealed class SelectionKeyComparer : IEqualityComparer<SelectionKey>
        {
            public static readonly SelectionKeyComparer Instance = new();

            public bool Equals(SelectionKey x, SelectionKey y)
            {
                return x.Equals(y);
            }

            public int GetHashCode(SelectionKey obj)
            {
                return obj.GetHashCode();
            }
        }

        private sealed class LegacyRandom : ISfxRandom
        {
            private readonly Random _random;

            internal LegacyRandom(int seed)
            {
                _random = new Random(seed);
            }

            public double NextDouble()
            {
                return _random.NextDouble();
            }
        }
    }
}
