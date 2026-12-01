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

        private readonly SfxSelection<SfxCue> _selection = new();
        private readonly Dictionary<SfxCue, SfxShuffleBag> _bags = new();
        private readonly DspWarmClipCache _warmClips = new();
        private ISfxRandom _takeAndPitch;
        private ISfxRandom _level;
        private ISfxRandom _brightness;

        private static float Draw(ISfxRandom source)
        {
            double draw = source.NextDouble();
            return double.IsNaN(draw) ? 0.5f : (float)draw;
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
                BagFor(cue).Reserve(variantCount);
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
        }

        internal void ClearHistory()
        {
            _selection.Clear();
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
            if (cue == null)
            {
                play = default;
                return false;
            }

            return TryResolve(cue, cue.TakeRevision, cue.Variation, cue.PitchJitter, cue.Volume, null, out play);
        }

        internal bool TryResolve(SfxCue cue, int takeRevision, SfxVariation variation, float legacyJitter, float cueVolume, float[] takeGains, out SfxPlayback play)
        {
            int count = cue == null ? 0 : cue.PlayableVariantCount;
            if (count == 0)
            {
                play = default;
                return false;
            }

            bool followed = _selection.TryFollow(cue, cue.FollowsTakeOf, count, out int index);
            if (followed)
            {
                RestartBag(cue);
            }
            else if (variation.UseShuffle)
            {
                int previous = _selection.TryGetLast(cue, out int last) ? last : -1;
                index = BagFor(cue).Next(count, takeRevision, previous, Draw(_takeAndPitch));
                _selection.Remember(cue, index);
            }
            else
            {
                RestartBag(cue);
                if (!_selection.TryNext(cue, count, Draw(_takeAndPitch), out index))
                {
                    play = default;
                    return false;
                }
            }

            if (!cue.TryGetPlayableVariant(index, out SfxVariant variant))
            {
                play = default;
                return false;
            }

            AudioClip clip = variant.Clip;
            if (clip == null)
            {
                if (!variant.HasRecipe || !_warmClips.TryGetOrRender(variant.Recipe, out clip))
                {
                    play = default;
                    return false;
                }
            }

            float startSeconds = cue.IsLooping ? 0f : AudioClipStart.Clamped(clip, variant.StartTimeSeconds);
            float pitch = variation.Pitch(legacyJitter, Draw(_takeAndPitch));
            float baseVolume = cueVolume * (takeGains == null ? variant.Gain : takeGains[index]);
            float volume = variation.Volume(baseVolume, Draw(_level), out float decibels);
            float cutoff = variation.UseLowPass ? variation.LowPassHertz(Draw(_brightness)) : 0f;
            play = new SfxPlayback(variant, clip, startSeconds, pitch, baseVolume, volume, decibels, cutoff, followed);
            return true;
        }

        private SfxShuffleBag BagFor(SfxCue cue)
        {
            if (!_bags.TryGetValue(cue, out SfxShuffleBag bag))
            {
                bag = new SfxShuffleBag();
                _bags.Add(cue, bag);
            }

            return bag;
        }

        private void RestartBag(SfxCue cue)
        {
            if (0 < _bags.Count && _bags.TryGetValue(cue, out SfxShuffleBag bag))
            {
                bag.Restart();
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
