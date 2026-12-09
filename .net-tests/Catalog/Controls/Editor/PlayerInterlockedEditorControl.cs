namespace WallstopStudios.DxAudio.Controls
{
    using System.Threading;
    using UnityEditor;

    // Test data that nothing compiles or ships: Editor code never runs in a player, so 64-bit Interlocked is allowed here.
    internal sealed class PlayerInterlockedEditorControl : EditorWindow
    {
        private long _shared;

        internal long ReadShared()
        {
            return Interlocked.Read(ref _shared);
        }
    }
}
