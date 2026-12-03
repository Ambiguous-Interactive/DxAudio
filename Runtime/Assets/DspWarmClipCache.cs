namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>
    /// Byte-budgeted LRU cache of warm-up rendered <see cref="AudioClip"/> instances keyed by <see cref="SfxRenderRecipe"/>
    /// content. Cache hits and repeated invalid-recipe lookups allocate nothing so warmed synthetic cues keep
    /// <see cref="SfxPlayer.Play(SfxCue)"/> allocation-free.
    /// </summary>
    public sealed class DspWarmClipCache
    {
        /// <summary>Default byte budget for cached synthetic clips (64 MiB).</summary>
        public const long DefaultBudgetBytes = DspWarmCache<int, object>.DefaultBudgetBytes;

        private const int MaximumFailedEntries = 256;

        private static readonly Action<AudioClip> DestroyClipAction = DestroyClip;

#if UNITY_EDITOR
        private static readonly HashSet<DspGraphAsset> ContentVersionVisited = new();
#endif

        /// <summary>Maximum PCM bytes retained before least-recently-used clips are evicted.</summary>
        public long BudgetBytes => _cache.BudgetBytes;

        /// <summary>Total PCM bytes currently retained across cached clips.</summary>
        public long UsedBytes => _cache.UsedBytes;

        /// <summary>Number of cached clips currently retained.</summary>
        public int Count => _cache.Count;

        /// <summary>Total clips evicted due to budget pressure over this cache's lifetime.</summary>
        public int EvictionCount => _cache.EvictionCount;

        /// <summary>Number of evicted clips deferred from destruction because an active voice still references them.</summary>
        public int RetiredCount => _retiredClips.Count;

        private readonly DspWarmCache<RecipeKey, AudioClip> _cache;
        private readonly DspWarmCache<RecipeKey, string> _failedErrors;
        private readonly List<AudioClip> _retiredClips;
        private readonly Action<AudioClip> _onEvict;
        private Func<AudioClip, bool> _isClipInUse;

        public DspWarmClipCache(long budgetBytes = DefaultBudgetBytes)
        {
            _cache = new DspWarmCache<RecipeKey, AudioClip>(budgetBytes);
            _failedErrors = new DspWarmCache<RecipeKey, string>(MaximumFailedEntries);
            _retiredClips = new List<AudioClip>();
            _onEvict = HandleEvictedClip;
            _isClipInUse = null;
        }

        internal static int ComputeGraphContentVersion(DspGraphAsset graph)
        {
#if UNITY_EDITOR
            if (graph == null)
            {
                return 0;
            }

            HashCode version = new();
            try
            {
                HashGraphContentVersion(graph, ContentVersionVisited, ref version);
            }
            finally
            {
                ContentVersionVisited.Clear();
            }

            return version.ToHashCode();
#else
            return 0;
#endif
        }

#if UNITY_EDITOR
        private static void HashGraphContentVersion(DspGraphAsset graph, HashSet<DspGraphAsset> visited, ref HashCode version)
        {
            if (graph == null)
            {
                return;
            }

            version.Add(graph.GetHashCode());
            if (!visited.Add(graph))
            {
                return;
            }

            version.Add(UnityEditor.EditorUtility.GetDirtyCount(graph));
            version.Add(graph.LoopLength);

            IReadOnlyList<DspExposedKnob> exposedKnobs = graph.ExposedKnobs;
            int exposedCount = exposedKnobs.Count;
            version.Add(exposedCount);
            for (int index = 0; index < exposedCount; ++index)
            {
                version.Add(exposedKnobs[index]);
            }

            IReadOnlyList<DspGraphNode> nodes = graph.Nodes;
            int nodeCount = nodes.Count;
            version.Add(nodeCount);
            for (int index = 0; index < nodeCount; ++index)
            {
                DspGraphNode node = nodes[index];
                if (node == null)
                {
                    continue;
                }

                DspSourceAsset source = node.Source;
                if (source != null)
                {
                    version.Add(source.GetHashCode());
                    version.Add(UnityEditor.EditorUtility.GetDirtyCount(source));
                }

                DspChainAsset chain = node.Chain;
                if (chain != null)
                {
                    version.Add(chain.GetHashCode());
                    version.Add(UnityEditor.EditorUtility.GetDirtyCount(chain));
                    IReadOnlyList<DspEffectAsset> effects = chain.Effects;
                    int effectCount = effects.Count;
                    for (int effectIndex = 0; effectIndex < effectCount; ++effectIndex)
                    {
                        DspEffectAsset effect = effects[effectIndex];
                        if (effect != null)
                        {
                            version.Add(effect.GetHashCode());
                            version.Add(UnityEditor.EditorUtility.GetDirtyCount(effect));
                        }
                    }
                }

                DspGraphAsset module = node.Module;
                if (module != null)
                {
                    HashGraphContentVersion(module, visited, ref version);
                }

                IReadOnlyList<DspKnobValue> knobValues = node.KnobValues;
                int knobCount = knobValues.Count;
                version.Add(knobCount);
                for (int knobIndex = 0; knobIndex < knobCount; ++knobIndex)
                {
                    version.Add(knobValues[knobIndex]);
                }
            }
        }
#endif

        private static void DestroyClip(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(clip);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(clip);
            }
        }

        /// <summary>Updates <see cref="BudgetBytes"/> and evicts least-recently-used clips above the new budget.</summary>
        public void SetBudgetBytes(long budgetBytes)
        {
            long previous = _cache.BudgetBytes;
            _cache.SetBudgetBytes(budgetBytes, _onEvict);
            if (previous < _cache.BudgetBytes)
            {
                _failedErrors.Clear();
            }

            FlushRetiredClips();
        }

        /// <summary>Looks up a previously rendered clip for <paramref name="recipe"/> without allocating.</summary>
        public bool TryGetCached(SfxRenderRecipe recipe, out AudioClip clip)
        {
            if (recipe == null || !recipe.CanRender)
            {
                clip = null;
                return false;
            }

            RecipeKey key = RecipeKey.ForLookup(recipe);
            if (!_cache.TryGet(in key, out AudioClip cached))
            {
                clip = null;
                return false;
            }

            if (cached == null)
            {
                _ = _cache.Remove(in key);
                clip = null;
                return false;
            }

            clip = cached;
            return true;
        }

        /// <summary>Returns the cached clip for <paramref name="recipe"/>, rendering and caching it on a miss.</summary>
        public bool TryGetOrRender(SfxRenderRecipe recipe, out AudioClip clip)
        {
            return TryGetOrRender(recipe, out clip, out _);
        }

        /// <summary>Returns the cached clip for <paramref name="recipe"/>, rendering and caching it on a miss with diagnostics.</summary>
        public bool TryGetOrRender(SfxRenderRecipe recipe, out AudioClip clip, out string error)
        {
            if (TryGetCached(recipe, out AudioClip cached))
            {
                clip = cached;
                error = string.Empty;
                return true;
            }

            if (recipe == null)
            {
                clip = null;
                error = "Render recipe is missing.";
                return false;
            }

            if (!recipe.IsEnabled)
            {
                clip = null;
                error = "Render recipe is disabled.";
                return false;
            }

            if (recipe.Graph == null)
            {
                clip = null;
                error = "Render recipe has no graph asset assigned.";
                return false;
            }

            if (!recipe.HasValidFormat)
            {
                clip = null;
                error = "Render recipe format is out of range.";
                return false;
            }

            RecipeKey lookupKey = RecipeKey.ForLookup(recipe);
            if (_failedErrors.TryGet(in lookupKey, out string cachedError))
            {
                clip = null;
                error = cachedError;
                return false;
            }

            FlushRetiredClips();

            long estimatedBytes = recipe.EstimatedPcmBytes;
            if (_cache.BudgetBytes < estimatedBytes)
            {
                string budgetError = $"Rendered clip ({estimatedBytes} B) exceeds the warm clip cache budget ({_cache.BudgetBytes} B).";
                RecordFailure(recipe, budgetError);
                clip = null;
                error = budgetError;
                return false;
            }

            if (!DspClipSink.TryRender(recipe, out AudioClip rendered, out string renderError))
            {
                RecordFailure(recipe, renderError);
                clip = null;
                error = renderError;
                return false;
            }

            RecipeKey storedKey = RecipeKey.CreateStored(recipe);
            if (!_cache.TryPut(in storedKey, rendered, estimatedBytes, _onEvict))
            {
                DestroyClip(rendered);
                const string CacheRejectedError = "Warm clip cache rejected the rendered clip.";
                RecordFailure(recipe, CacheRejectedError);
                clip = null;
                error = CacheRejectedError;
                return false;
            }

            clip = rendered;
            error = string.Empty;
            return true;
        }

        /// <summary>Pre-renders and caches <paramref name="recipe"/> ahead of playback.</summary>
        public bool Warm(SfxRenderRecipe recipe)
        {
            return TryGetOrRender(recipe, out _, out _);
        }

        /// <summary>Destroys any evicted clips that are no longer referenced by a live voice without allocating.</summary>
        public void FlushRetiredClips()
        {
            for (int index = _retiredClips.Count - 1; 0 <= index; --index)
            {
                AudioClip retired = _retiredClips[index];
                if (retired == null)
                {
                    RemoveRetiredAtSwapBack(index);
                    continue;
                }

                if (_isClipInUse != null && _isClipInUse(retired))
                {
                    continue;
                }

                RemoveRetiredAtSwapBack(index);
                DestroyClip(retired);
            }
        }

        /// <summary>Destroys and removes every cached and retired clip from this cache.</summary>
        public void Clear()
        {
            Clear(deferInUse: false);
        }

        /// <summary>
        /// Clears all cached entries. When <paramref name="deferInUse"/> is <see langword="true"/>, clips still
        /// referenced by a live voice are deferred into the retired queue instead of being destroyed immediately.
        /// </summary>
        public void Clear(bool deferInUse)
        {
            if (deferInUse)
            {
                _cache.Clear(_onEvict);
                FlushRetiredClips();
                _failedErrors.Clear();
                return;
            }

            _cache.Clear(DestroyClipAction);
            foreach (AudioClip retired in _retiredClips)
            {
                DestroyClip(retired);
            }

            _retiredClips.Clear();
            _failedErrors.Clear();
        }

        internal void SetClipInUsePredicate(Func<AudioClip, bool> predicate)
        {
            _isClipInUse = predicate;
        }

        private void HandleEvictedClip(AudioClip clip)
        {
            if (clip == null)
            {
                return;
            }

            if (_isClipInUse != null && _isClipInUse(clip))
            {
                _retiredClips.Add(clip);
                return;
            }

            DestroyClip(clip);
        }

        private void RemoveRetiredAtSwapBack(int index)
        {
            int last = _retiredClips.Count - 1;
            if (index < last)
            {
                _retiredClips[index] = _retiredClips[last];
            }

            _retiredClips.RemoveAt(last);
        }

        private void RecordFailure(SfxRenderRecipe recipe, string error)
        {
            RecipeKey storedKey = RecipeKey.CreateStored(recipe);
            _ = _failedErrors.TryPut(in storedKey, error, 1L);

            string graphName = recipe.Graph != null && !string.IsNullOrWhiteSpace(recipe.Graph.name) ? recipe.Graph.name : "unnamed graph";
            Debug.LogWarning($"DxAudio failed to render synthetic take from '{graphName}': {error}");
        }

        private readonly struct RecipeKey : IEquatable<RecipeKey>
        {
            private int KnobCount => _storedKnobs != null ? _storedKnobs.Length : (_lookupKnobs != null ? _lookupKnobs.Count : 0);

            private readonly int _graphId;
            private readonly int _graphContentVersion;
            private readonly DspGraphAsset _graph;
            private readonly ulong _seed;
            private readonly int _totalFrames;
            private readonly int _sampleRate;
            private readonly int _channels;
            private readonly float _attenuationDecibels;
            private readonly List<SfxRenderKnob> _lookupKnobs;
            private readonly SfxRenderKnob[] _storedKnobs;
            private readonly int _hash;

            private RecipeKey(
                int graphId,
                int graphContentVersion,
                DspGraphAsset graph,
                ulong seed,
                int totalFrames,
                int sampleRate,
                int channels,
                float attenuationDecibels,
                List<SfxRenderKnob> lookupKnobs,
                SfxRenderKnob[] storedKnobs,
                int hash
            )
            {
                _graphId = graphId;
                _graphContentVersion = graphContentVersion;
                _graph = graph;
                _seed = seed;
                _totalFrames = totalFrames;
                _sampleRate = sampleRate;
                _channels = channels;
                _attenuationDecibels = attenuationDecibels;
                _lookupKnobs = lookupKnobs;
                _storedKnobs = storedKnobs;
                _hash = hash;
            }

            internal static RecipeKey ForLookup(SfxRenderRecipe recipe)
            {
                DspGraphAsset graph = recipe.Graph;
                int graphId = graph != null ? graph.GetHashCode() : 0;
                int graphContentVersion = DspWarmClipCache.ComputeGraphContentVersion(graph);
                int frames = recipe.TotalFrames;
                int rate = recipe.ResolvedSampleRate;
                int channels = recipe.ResolvedChannels;
                float attenuation = recipe.AttenuationDecibels;
                List<SfxRenderKnob> knobs = recipe.KnobsList;
                int hash = ComputeHash(graphId, graphContentVersion, recipe.Seed, frames, rate, channels, attenuation, knobs);
                return new RecipeKey(graphId, graphContentVersion, graph, recipe.Seed, frames, rate, channels, attenuation, knobs, null, hash);
            }

            internal static RecipeKey CreateStored(SfxRenderRecipe recipe)
            {
                DspGraphAsset graph = recipe.Graph;
                int graphId = graph != null ? graph.GetHashCode() : 0;
                int graphContentVersion = DspWarmClipCache.ComputeGraphContentVersion(graph);
                int frames = recipe.TotalFrames;
                int rate = recipe.ResolvedSampleRate;
                int channels = recipe.ResolvedChannels;
                float attenuation = recipe.AttenuationDecibels;
                List<SfxRenderKnob> knobs = recipe.KnobsList;
                int count = knobs != null ? knobs.Count : 0;
                SfxRenderKnob[] stored = count == 0 ? Array.Empty<SfxRenderKnob>() : new SfxRenderKnob[count];
                for (int index = 0; index < count; ++index)
                {
                    stored[index] = knobs[index];
                }

                int hash = ComputeHash(graphId, graphContentVersion, recipe.Seed, frames, rate, channels, attenuation, knobs);
                return new RecipeKey(graphId, graphContentVersion, graph, recipe.Seed, frames, rate, channels, attenuation, null, stored, hash);
            }

            private static int ComputeHash(int graphId, int graphContentVersion, ulong seed, int frames, int rate, int channels, float attenuation, List<SfxRenderKnob> knobs)
            {
                HashCode hash = new();
                hash.Add(graphId);
                hash.Add(graphContentVersion);
                hash.Add(seed);
                hash.Add(frames);
                hash.Add(rate);
                hash.Add(channels);
                hash.Add(attenuation);
                if (knobs != null)
                {
                    hash.Add(knobs.Count);
                    foreach (SfxRenderKnob knob in knobs)
                    {
                        hash.Add(knob);
                    }
                }
                else
                {
                    hash.Add(0);
                }

                return hash.ToHashCode();
            }

            public bool Equals(RecipeKey other)
            {
                if (
                    _hash != other._hash
                    || _graphId != other._graphId
                    || _graphContentVersion != other._graphContentVersion
                    || _seed != other._seed
                    || _totalFrames != other._totalFrames
                    || _sampleRate != other._sampleRate
                    || _channels != other._channels
                    || !_attenuationDecibels.Equals(other._attenuationDecibels)
                    || _graph != other._graph
                )
                {
                    return false;
                }

                int count = KnobCount;
                if (count != other.KnobCount)
                {
                    return false;
                }

                for (int index = 0; index < count; ++index)
                {
                    if (!GetKnob(index).Equals(other.GetKnob(index)))
                    {
                        return false;
                    }
                }

                return true;
            }

            public override bool Equals(object obj)
            {
                return obj is RecipeKey other && Equals(other);
            }

            public override int GetHashCode()
            {
                return _hash;
            }

            private SfxRenderKnob GetKnob(int index)
            {
                return _storedKnobs != null ? _storedKnobs[index] : _lookupKnobs[index];
            }
        }
    }
}
