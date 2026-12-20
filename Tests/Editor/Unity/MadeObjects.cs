namespace WallstopStudios.DxAudio.Tests.Editor
{
    using System;
    using System.Collections.Generic;
    using UnityEngine;
    using Object = UnityEngine.Object;

    /// <summary>
    /// Destroys every Unity object a single test made when the test's <c>using</c> scope ends.
    /// </summary>
    /// <remarks>
    /// One instance per test body keeps ownership visible and stops a failing test from leaking its objects into the
    /// next one. Loop handles are not tracked: a test stops a loop through <c>SfxPlayer.StopLoop</c>.
    /// </remarks>
    internal sealed class MadeObjects : IDisposable
    {
        private readonly List<Object> _made = new();

        private static void DestroyTracked(Object value)
        {
            if (value != null && value is GameObject host && host.TryGetComponent(out SfxPlayer player))
            {
                player.Library = null;
            }

            Object.DestroyImmediate(value);
        }

        public T Track<T>(T made)
            where T : Object
        {
            _made.Add(made);
            return made;
        }

        public void DestroyNow(Object value)
        {
            if (!_made.Contains(value))
            {
                throw new ArgumentException("Only objects registered with this scope can be destroyed through it.", nameof(value));
            }

            DestroyTracked(value);
        }

        public void Dispose()
        {
            foreach (Object made in _made)
            {
                if (made != null)
                {
                    DestroyTracked(made);
                }
            }

            _made.Clear();
        }
    }
}
