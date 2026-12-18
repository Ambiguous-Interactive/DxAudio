namespace WallstopStudios.DxAudio.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    /// <summary>Reads the strongest live gain reduction at each authored effect slot, in decibels.</summary>
    /// <remarks>Use on the editor thread. Readings can change as the audio thread finishes a block.
    /// After an edit, readings from an older set or order of stages are skipped until those stages match again.</remarks>
    public static class DspChainMeter
    {
        /// <summary>Scans active hosts and mix buses in Play Mode. Returns null when no live chain matches.</summary>
        /// <remarks>For repeated sampling, cache the hosts and buses and call <see cref="TryRead"/>.</remarks>
        public static float[] Read(DspChainAsset asset)
        {
            if (!Application.isPlaying || asset == null || asset.Effects.Count == 0)
            {
                return null;
            }

            AudioFilterHost[] hosts = Resources.FindObjectsOfTypeAll<AudioFilterHost>();
            AudioMixBus[] buses = Resources.FindObjectsOfTypeAll<AudioMixBus>();
            return Collect(asset, hosts, buses, null);
        }

        /// <summary>Reads a selection of sounding voices and active buses. Either list can be null.</summary>
        /// <remarks>
        /// Supply one value per authored slot. Empty slots read zero. When the same chain runs more than once,
        /// each slot shows its lowest reading across all passes. False means there is no matching live chain
        /// or the buffer is too short. Read the buffer only on success.
        /// </remarks>
        public static bool TryRead(DspChainAsset asset, IReadOnlyList<AudioFilterHost> hosts, IReadOnlyList<AudioMixBus> buses, float[] decibels)
        {
            return asset != null && decibels != null && asset.Count <= decibels.Length && Collect(asset, hosts, buses, decibels) != null;
        }

        private static float[] Collect(DspChainAsset asset, IReadOnlyList<AudioFilterHost> hosts, IReadOnlyList<AudioMixBus> buses, float[] buffer)
        {
            float[] readings = null;
            IReadOnlyList<DspEffectAsset> effects = asset.Effects;
            int hostCount = hosts?.Count ?? 0;
            for (int index = 0; index < hostCount; ++index)
            {
                AudioFilterHost host = hosts[index];
                if (host == null || (host.Chain != asset && host.PlayChain != asset && host.BusChain != asset) || !host.isActiveAndEnabled || !host.IsSounding)
                {
                    continue;
                }
                if (host.Chain == asset)
                {
                    Include(host.MeterChain(asset), effects, buffer, ref readings);
                }
                if (host.PlayChain == asset)
                {
                    Include(host.MeterPlayChain(asset), effects, buffer, ref readings);
                }
                if (host.BusChain == asset)
                {
                    Include(host.MeterBusChain(asset), effects, buffer, ref readings);
                }
            }

            int busCount = buses?.Count ?? 0;
            for (int index = 0; index < busCount; ++index)
            {
                AudioMixBus bus = buses[index];
                if (bus != null && bus.Chain == asset && bus.isActiveAndEnabled)
                {
                    Include(bus.MeterChain(asset), effects, buffer, ref readings);
                }
            }
            return readings;
        }

        private static void Include(DspChain chain, IReadOnlyList<DspEffectAsset> effects, float[] buffer, ref float[] decibels)
        {
            if (chain == null)
            {
                return;
            }

            int stage = 0;
            int slots = effects.Count;
            if (decibels == null)
            {
                decibels = buffer ?? new float[slots];
                if (buffer != null)
                {
                    Array.Clear(buffer, 0, slots);
                }
            }
            for (int slot = 0; slot < slots; ++slot)
            {
                if (effects[slot] == null)
                {
                    continue;
                }
                float reduction = chain[stage].GainReductionDecibels;
                if (reduction < decibels[slot])
                {
                    decibels[slot] = reduction;
                }
                ++stage;
            }
        }
    }
}
