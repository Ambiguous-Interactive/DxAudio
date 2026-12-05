namespace WallstopStudios.DxAudio
{
    using UnityEngine;

    /// <summary>Ends a Unity object's life the way the current mode allows.</summary>
    /// <remarks>
    /// Mirrors unity-helpers' <c>SmartDestroy</c>. It is a plain static method, not an extension, so an assembly that sees these
    /// internals and also imports unity-helpers never finds two <c>SmartDestroy</c> extensions on <c>UnityEngine.Object</c>.
    /// </remarks>
    internal static class UnityObjectLifetime
    {
        /// <summary>
        /// Destroys <paramref name="value"/> now in edit mode, or at the end of the frame in play mode. A missing or already destroyed
        /// object is ignored.
        /// </summary>
        internal static void SmartDestroy(Object value)
        {
            if (value == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                Object.Destroy(value);
            }
            else
            {
                Object.DestroyImmediate(value);
            }
        }
    }
}
