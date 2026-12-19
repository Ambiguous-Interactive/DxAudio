namespace WallstopStudios.DxAudio.Controls
{
    using System.Collections;
    using System.Collections.Generic;
    using UnityEngine;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    // Unity runs its analyzers on player code that the .NET projects never compile (#476). Each Unity rule here needs a type or member that SourceChecks.UnityTypes declares.
    internal sealed class UnityAnalyzersPlayerControl : MonoBehaviour
    {
        private readonly float[] _block = new float[64];

        [SerializeField]
        private List<List<int>> _nested = new(); // flagged: WUH002

        [SerializeField]
        private AudioSource _source;

        internal static void Plot(Rect plot, float[] curve, float[] xs)
        {
            // WUH019 leaves a loop that reads a property outside System, so Unity reports nothing here, and neither may the checks.
            for (int index = 0; index < curve.Length; ++index)
            {
                xs[index] = plot.xMin + ((plot.xMax - plot.xMin) * index);
            }
        }

        internal static void Seed(int seed)
        {
            Random.InitState(seed); // flagged: WUH005
        }

        internal void Fill(int channels)
        {
            for (int index = 0; index < _block.Length; ++index) // flagged: WUH019
            {
                _block[index] = ((index / channels) & 1) == 0 ? 1f : -1f;
            }
        }

        internal bool Playable(AudioClip clip)
        {
            bool live = _source?.name != null; // flagged: WUH003
            return live && clip is not null && 0 < _nested.Count; // flagged: WUH003
        }

        internal bool HasListener()
        {
            return GetComponent<AudioListener>() != null; // flagged: WUH017
        }

        internal float Draw()
        {
            return Random.value; // flagged: WUH005
        }

        internal void Begin()
        {
            StartCoroutine(Run()); // flagged: WUH007
        }

        private IEnumerator Run()
        {
            yield return null;
        }
    }
}
