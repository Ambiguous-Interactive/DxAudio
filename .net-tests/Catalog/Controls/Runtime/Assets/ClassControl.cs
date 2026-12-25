namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using UnityEngine;

    // Test data, as in AssetFactoriesControl.cs: options that are a class.
    public sealed class ClassControlOptions { }

    public sealed class ClassControl : ScriptableObject
    {
        public static ClassControl Create(in ClassControlOptions options) // flagged: asset-factory
        {
            throw new InvalidOperationException();
        }
    }
}
