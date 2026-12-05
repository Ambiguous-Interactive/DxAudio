namespace WallstopStudios.DxAudio
{
    using System;
    using System.Buffers;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>Renders an <see cref="SfxRenderRecipe"/> offline into PCM samples or a non-streaming Unity <see cref="AudioClip"/>.</summary>
    public static class DspClipSink
    {
        /// <summary>Internal block size used by <see cref="DspRenderer"/> while rendering clips.</summary>
        public const int RenderBlockFrames = 256;

        /// <summary>Most frames <see cref="TryRender"/> passes to one <see cref="AudioClip.SetData(float[], int)"/> call: 16 render blocks.</summary>
        internal const int ClipChunkFrames = 16 * RenderBlockFrames;

        /// <summary>Validates <paramref name="recipe"/> against its graph and parameter bindings without allocating a clip.</summary>
        public static bool TryValidate(SfxRenderRecipe recipe, out string error)
        {
            if (!TryPrepareRenderer(recipe, out _, out _, out _, out _, out _, out string prepareError))
            {
                error = prepareError;
                return false;
            }

            error = string.Empty;
            return true;
        }

        /// <summary>Renders <paramref name="recipe"/> into interleaved float PCM samples.</summary>
        public static bool TryRenderPcm(SfxRenderRecipe recipe, out float[] samples, out int frameCount, out int channels, out int sampleRate, out string error)
        {
            if (!TryPrepareRenderer(recipe, out DspRenderer renderer, out int frames, out long warmupFrames, out int channelCount, out int rate, out string prepareError))
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                error = prepareError;
                return false;
            }

            long totalSamples = (long)frames * channelCount;
            if (totalSamples <= 0L || int.MaxValue < totalSamples)
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                error = "Render recipe PCM buffer size exceeds supported limits.";
                return false;
            }

            float[] pcm = new float[(int)totalSamples];
            if (!DspRenderStream.TryFill(renderer, warmupFrames, GainOf(recipe), pcm, out string renderError))
            {
                samples = null;
                frameCount = 0;
                channels = 0;
                sampleRate = 0;
                error = renderError;
                return false;
            }

            samples = pcm;
            frameCount = frames;
            channels = channelCount;
            sampleRate = rate;
            error = string.Empty;
            return true;
        }

        /// <summary>
        /// Renders <paramref name="recipe"/> into a non-streaming Unity <see cref="AudioClip"/> via
        /// <see cref="AudioClip.Create(string, int, int, int, bool)"/> and <see cref="AudioClip.SetData(float[], int)"/>. It
        /// writes the clip through one chunk of at most <see cref="ClipChunkFrames"/> frames, so its scratch memory does not
        /// grow with the clip. A WebGL player ignores the offset, so there the chunk is the whole clip and one write fills it.
        /// </summary>
        public static bool TryRender(SfxRenderRecipe recipe, out AudioClip clip, out string error)
        {
            if (!TryPrepareRenderer(recipe, out DspRenderer renderer, out int frames, out long warmupFrames, out int channels, out int sampleRate, out string prepareError))
            {
                clip = null;
                error = prepareError;
                return false;
            }

            string graphName = recipe.Graph.name;
            string clipName = string.IsNullOrWhiteSpace(graphName) ? "DxAudio Synthetic Clip" : $"DxAudio Synthetic ({graphName})";
            AudioClip created = AudioClip.Create(clipName, frames, channels, sampleRate, stream: false);
            if (created == null)
            {
                clip = null;
                error = "Unity refused to create a non-streaming AudioClip for this render recipe.";
                return false;
            }

            created.hideFlags = HideFlags.DontSave;
            int chunkLimit = DxAudioAudioCapabilities.SupportsClipWriteOffsets ? ClipChunkFrames : frames;
            int chunkFrames = frames < chunkLimit ? frames : chunkLimit;
            ClipWriter writer = new(created);
            if (!DspRenderStream.TryStream(renderer, warmupFrames, frames, GainOf(recipe), new float[chunkFrames * channels], ref writer, out string renderError))
            {
                DestroyClip(created);
                clip = null;
                error = renderError;
                return false;
            }

            clip = created;
            error = string.Empty;
            return true;
        }

        /// <summary>Destroys <paramref name="clip"/> now in edit mode, or at the end of the frame in play mode.</summary>
        internal static void DestroyClip(AudioClip clip)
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

        private static float GainOf(SfxRenderRecipe recipe)
        {
            float attenuation = recipe.AttenuationDecibels;
            return attenuation < 0f ? AudioMath.DecibelsToLinear(attenuation) : 1f;
        }

        private static bool TryPrepareRenderer(
            SfxRenderRecipe recipe,
            out DspRenderer renderer,
            out int frameCount,
            out long warmupFrames,
            out int channels,
            out int sampleRate,
            out string error
        )
        {
            if (recipe == null)
            {
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = "Render recipe is missing.";
                return false;
            }

            if (!recipe.IsEnabled)
            {
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = "Render recipe is disabled.";
                return false;
            }

            if (recipe.Graph == null)
            {
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = "Render recipe has no graph asset assigned.";
                return false;
            }

            if (
                !AudioMath.IsFinite(recipe.LengthSeconds)
                || recipe.LengthSeconds < SfxRenderRecipe.MinimumLengthSeconds
                || SfxRenderRecipe.MaximumLengthSeconds < recipe.LengthSeconds
            )
            {
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = $"Render recipe length must be between {SfxRenderRecipe.MinimumLengthSeconds:0.###} s and {SfxRenderRecipe.MaximumLengthSeconds:0.#} s.";
                return false;
            }

            int rate = recipe.ResolvedSampleRate;
            if (rate < SfxRenderRecipe.MinimumSampleRate || SfxRenderRecipe.MaximumSampleRate < rate)
            {
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = $"Render recipe sample rate must be between {SfxRenderRecipe.MinimumSampleRate} Hz and {SfxRenderRecipe.MaximumSampleRate} Hz.";
                return false;
            }

            int channelCount = recipe.ResolvedChannels;
            if (channelCount < 1 || SfxRenderRecipe.MaximumChannels < channelCount)
            {
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = $"Render recipe channel count must be between 1 and {SfxRenderRecipe.MaximumChannels}.";
                return false;
            }

            if (!recipe.Graph.HasSourceNodes)
            {
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = "Render recipe graph has no source nodes to synthesize audio.";
                return false;
            }

            if (!recipe.Graph.TryCreateGraph(out DspGraph graph, out int inputNode, out int outputNode))
            {
                IReadOnlyList<string> problems = recipe.Graph.FindProblems();
                string detail = 0 < problems.Count ? problems[0] : "The graph asset cannot be built.";
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = detail;
                return false;
            }

            int frames = recipe.TotalFrames;
            long resolvedWarmupFrames = 0L;
            if (recipe.Graph.LoopLength.IsLooped)
            {
                long maxWarmupFrames = (long)Math.Round((double)SfxRenderRecipe.MaximumLengthSeconds * rate, MidpointRounding.AwayFromZero);
                if (
                    !recipe.Graph.LoopLength.TryGetLoopFrames(rate, out long declaredLoopFrames)
                    || maxWarmupFrames < declaredLoopFrames
                    || long.MaxValue - frames < declaredLoopFrames
                )
                {
                    renderer = null;
                    frameCount = 0;
                    warmupFrames = 0L;
                    channels = 0;
                    sampleRate = 0;
                    error = $"Render recipe graph declares an invalid or oversized loop length (max warm-up is {SfxRenderRecipe.MaximumLengthSeconds:0.#} s).";
                    return false;
                }

                resolvedWarmupFrames = declaredLoopFrames;
            }

            long totalRenderFrames = resolvedWarmupFrames + frames;
            DspRenderer built = new();
            if (!built.TryPrepare(graph, inputNode, outputNode, rate, RenderBlockFrames, channelCount, recipe.Seed, totalRenderFrames, out string prepareError))
            {
                renderer = null;
                frameCount = 0;
                warmupFrames = 0;
                channels = 0;
                sampleRate = 0;
                error = prepareError;
                return false;
            }

            const int stackNodeThreshold = 64;
            int nodeCount = graph.NodeCount;
            bool[] rentedTriggered = null;
            bool[] rentedHasVelocity = null;
            float[] rentedVelocities = null;

            try
            {
                Span<bool> explicitlyTriggered =
                    nodeCount <= stackNodeThreshold ? stackalloc bool[nodeCount] : (rentedTriggered = ArrayPool<bool>.Shared.Rent(nodeCount)).AsSpan(0, nodeCount);
                Span<bool> hasVelocityOverride =
                    nodeCount <= stackNodeThreshold ? stackalloc bool[nodeCount] : (rentedHasVelocity = ArrayPool<bool>.Shared.Rent(nodeCount)).AsSpan(0, nodeCount);
                Span<float> velocityOverrides =
                    nodeCount <= stackNodeThreshold ? stackalloc float[nodeCount] : (rentedVelocities = ArrayPool<float>.Shared.Rent(nodeCount)).AsSpan(0, nodeCount);

                explicitlyTriggered.Clear();
                hasVelocityOverride.Clear();
                velocityOverrides.Clear();

                List<SfxRenderKnob> knobs = recipe.KnobsList;
                if (knobs != null)
                {
                    foreach (SfxRenderKnob knob in knobs)
                    {
                        if (!built.TryScheduleParameter(0L, knob.NodePath, knob.ParameterKey, knob.Value))
                        {
                            renderer = null;
                            frameCount = 0;
                            warmupFrames = 0;
                            channels = 0;
                            sampleRate = 0;
                            error = $"Render recipe knob '{knob.NodePath}.{knob.ParameterKey}' is invalid or unsupported by the graph.";
                            return false;
                        }

                        if (graph.TryFindNode(knob.NodePath, out int nodeIndex) && graph.TryGetSource(nodeIndex, out _))
                        {
                            if (string.Equals(knob.ParameterKey, "trigger", StringComparison.Ordinal))
                            {
                                explicitlyTriggered[nodeIndex] = true;
                                if (0L < resolvedWarmupFrames && !built.TryScheduleParameter(resolvedWarmupFrames, knob.NodePath, knob.ParameterKey, knob.Value))
                                {
                                    renderer = null;
                                    frameCount = 0;
                                    warmupFrames = 0L;
                                    channels = 0;
                                    sampleRate = 0;
                                    error = $"Render recipe could not schedule loop-start trigger for '{knob.NodePath}'.";
                                    return false;
                                }
                            }
                            else if (string.Equals(knob.ParameterKey, "velocity", StringComparison.Ordinal))
                            {
                                hasVelocityOverride[nodeIndex] = true;
                                velocityOverrides[nodeIndex] = knob.Value;
                            }
                        }
                    }
                }

                for (int nodeIndex = 0; nodeIndex < nodeCount; ++nodeIndex)
                {
                    if (explicitlyTriggered[nodeIndex] || graph.HasIncomingModulation(nodeIndex, "trigger") || !graph.TryGetSource(nodeIndex, out DspSource source))
                    {
                        continue;
                    }

                    float triggerValue = hasVelocityOverride[nodeIndex] ? velocityOverrides[nodeIndex] : (source.TryGetParameter("velocity", out float velocity) ? velocity : 1f);
                    if (0f < triggerValue)
                    {
                        string sourcePath = graph.GetNodePath(nodeIndex);
                        if (
                            !built.TryScheduleParameter(0L, sourcePath, "trigger", triggerValue)
                            || (0L < resolvedWarmupFrames && !built.TryScheduleParameter(resolvedWarmupFrames, sourcePath, "trigger", triggerValue))
                        )
                        {
                            renderer = null;
                            frameCount = 0;
                            warmupFrames = 0;
                            channels = 0;
                            sampleRate = 0;
                            error = $"Render recipe could not schedule automatic frame-zero trigger for source '{sourcePath}'.";
                            return false;
                        }
                    }
                }
            }
            finally
            {
                if (rentedTriggered != null)
                {
                    ArrayPool<bool>.Shared.Return(rentedTriggered);
                }

                if (rentedHasVelocity != null)
                {
                    ArrayPool<bool>.Shared.Return(rentedHasVelocity);
                }

                if (rentedVelocities != null)
                {
                    ArrayPool<float>.Shared.Return(rentedVelocities);
                }
            }

            renderer = built;
            frameCount = frames;
            warmupFrames = resolvedWarmupFrames;
            channels = channelCount;
            sampleRate = rate;
            error = string.Empty;
            return true;
        }

        /// <summary>Writes each chunk into the clip. <see cref="AudioClip.SetData(float[], int)"/> takes its offset in frames.</summary>
        private readonly struct ClipWriter : IDspFrameSink
        {
            private readonly AudioClip _clip;

            internal ClipWriter(AudioClip clip)
            {
                _clip = clip;
            }

            public bool TryWrite(float[] samples, int startFrame, out string error)
            {
                if (!_clip.SetData(samples, startFrame))
                {
                    error = "AudioClip.SetData failed while populating the rendered clip.";
                    return false;
                }

                error = string.Empty;
                return true;
            }
        }
    }
}
