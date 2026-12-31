namespace WallstopStudios.DxAudio.Components
{
    using System;

    /// <summary>When <see cref="SfxEmitter"/> plays its cue automatically.</summary>
    public enum SfxEmitterTrigger
    {
        [Obsolete("Choose a specific trigger event; Unknown is the value an unset field holds.", true)]
        Unknown = 0,

        /// <summary>Play only when <see cref="SfxEmitter.Trigger()"/> is called from code or a UnityEvent.</summary>
        Manual = 1,

        /// <summary>Play each time Unity runs <c>OnEnable</c>.</summary>
        OnEnable = 2,

        /// <summary>Play once when Unity runs <c>Start</c>.</summary>
        Start = 3,

        /// <summary>Play when a matching collider enters a trigger on this GameObject.</summary>
        OnTriggerEnter = 4,

        /// <summary>Play when a matching collider collides with this GameObject.</summary>
        OnCollisionEnter = 5,
    }
}
