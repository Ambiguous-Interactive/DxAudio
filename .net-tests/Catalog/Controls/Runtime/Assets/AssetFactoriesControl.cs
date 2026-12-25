namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // The options are ref structs, which WUH023 asks for no equality.
    public ref struct AssetFactoriesControlOptions { }

    public ref struct AssetFactoriesControlOptions<TValue> { }

    public ref struct AssetFactoriesControlHelpersOptions { }

    public sealed class AssetFactoriesControl : ScriptableObject
    {
        // An asset as input, a result with no asset in it and a member of an instance give no asset.
        public static bool IsSame(AssetFactoriesControl first, AssetFactoriesControl second)
        {
            return ReferenceEquals(first, second);
        }

        public static AudioClip Render(float seconds)
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl Create(in AssetFactoriesControlOptions options)
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl Create(AssetFactoriesControlOptions options) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl Create(in AssetFactoriesControlOptions<int> options) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl Create(in Elsewhere.AssetFactoriesControlOptions options) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl Create<TOwner>(in AssetFactoriesControlOptions options) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl Create() // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl Create(in AssetFactoriesControlOptions options, float volume) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl Create(IEnumerable<AudioClip> clips, int voices = 16) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl From(in AssetFactoriesControlOptions options) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static bool TryCreate(float volume, out AssetFactoriesControl asset) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static void Replace(ref AssetFactoriesControl asset) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static AssetFactoriesControl[] CreateMany(float volume) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static IReadOnlyList<List<AssetFactoriesControl>> CreateGroups(float volume) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static (AssetFactoriesControl Asset, string Problem) TryMake(float volume) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static implicit operator AssetFactoriesControl(float volume) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static implicit operator float(AssetFactoriesControl asset)
        {
            throw new InvalidOperationException();
        }

        internal static AssetFactoriesControl From(float volume)
        {
            throw new InvalidOperationException();
        }

        private static AssetFactoriesControl Make(float volume)
        {
            throw new InvalidOperationException();
        }

        public bool TryFind(string key, out AssetFactoriesControl found)
        {
            throw new InvalidOperationException();
        }
    }

    public static class AssetFactoriesControlHelpers
    {
        public static AssetFactoriesControl Make(this AudioClip clip, float volume) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static NamedLikeItsNodeAsset Create(in AssetFactoriesControlHelpersOptions options) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        public static TAsset Make<TAsset>(float volume) // flagged: asset-factory
            where TAsset : ScriptableObject
        {
            throw new InvalidOperationException();
        }

        public static TList MakeList<TList>(float volume) // flagged: asset-factory
            where TList : List<AssetFactoriesControl>
        {
            throw new InvalidOperationException();
        }

        public static TValue Largest<TValue>(TValue first, TValue second)
            where TValue : IComparable<TValue>
        {
            throw new InvalidOperationException();
        }
    }

    internal static class HiddenFactoriesControl
    {
        public static AssetFactoriesControl Make(float volume)
        {
            throw new InvalidOperationException();
        }
    }
}

namespace WallstopStudios.DxAudio.Controls.Elsewhere
{
    public ref struct AssetFactoriesControlOptions { }
}
