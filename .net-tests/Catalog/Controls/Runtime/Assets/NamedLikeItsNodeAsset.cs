namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using UnityEngine;

    // Test data, as in AssetFactoriesControl.cs: options named like the node of an asset, without "Asset".
    public ref struct NamedLikeItsNodeOptions { }

    public class NamedLikeItsNodeAsset : ScriptableObject
    {
        public static NamedLikeItsNodeAsset Create(in NamedLikeItsNodeOptions options)
        {
            throw new InvalidOperationException();
        }

        public static NamedLikeItsNodeAsset Create(in AssetFactoriesControlOptions options) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }

        protected static NamedLikeItsNodeAsset Make(float volume) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }
    }
}
