namespace WallstopStudios.DxAudio.Controls
{
    using UnityEditor;

    // Test data that nothing compiles or ships: Editor code is outside the Runtime/ float-to-int scope.
    internal sealed class FloatToIntCastsEditorControl : EditorWindow
    {
        internal int CastInEditor(float value)
        {
            return (int)value;
        }
    }
}
