using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("WallstopStudios.DxAudio.Integration.DxMessaging")]
[assembly: InternalsVisibleTo("WallstopStudios.DxAudio.Integration.UnityHelpers")]
[assembly: InternalsVisibleTo("WallstopStudios.DxAudio.WebGL")]
[assembly: InternalsVisibleTo("WallstopStudios.DxAudio.Tests.Editor")]
[assembly: InternalsVisibleTo("WallstopStudios.DxAudio.Tests.Components")]
[assembly: InternalsVisibleTo("WallstopStudios.DxAudio.Tests.Integration.DxMessaging")]

#if UNITY_EDITOR
[assembly: InternalsVisibleTo("WallstopStudios.DxAudio.Editor")]
#endif
