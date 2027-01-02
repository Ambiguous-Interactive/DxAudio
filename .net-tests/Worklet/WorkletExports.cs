namespace WallstopStudios.DxAudio.Worklet
{
    using System;
    using System.Collections.Generic;
    using System.Runtime.InteropServices;
    using System.Text;

    /// <summary>The functions that <c>dxaudio-worklet.js</c> calls. Each voice of a page is a handle in one instance of the module.</summary>
    internal static class WorkletExports
    {
        /// <summary>Changes with each change to these functions, because a browser can hold an old file of one half.</summary>
        private const int Version = 1;

        // A JavaScript number holds each integer below this. A longer graph has no end.
        private const double EndlessFrames = 9_007_199_254_740_992d;

        private static readonly List<WorkletVoice> Voices = new();
        private static string _error = string.Empty;

        [UnmanagedCallersOnly(EntryPoint = "dx_version")]
        public static int GetVersion()
        {
            return Version;
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_alloc")]
        public static IntPtr Allocate(int bytes)
        {
            return Marshal.AllocHGlobal(bytes);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_free")]
        public static void Free(IntPtr memory)
        {
            Marshal.FreeHGlobal(memory);
        }

        /// <summary>Returns a handle from 0, or -1 with a reason for <see cref="CopyError"/>.</summary>
        [UnmanagedCallersOnly(EntryPoint = "dx_open")]
        public static int Open(
            IntPtr document,
            int documentBytes,
            int sampleRate,
            int channels,
            int blockFrames,
            uint seedLow,
            uint seedHigh,
            double totalFrames,
            int parameterCapacity
        )
        {
            try
            {
                string text = Marshal.PtrToStringUTF8(document, documentBytes);
                long frames = totalFrames < EndlessFrames ? (long)totalFrames : long.MaxValue;
                ulong seed = ((ulong)seedHigh << 32) | seedLow;
                if (!WorkletVoice.TryOpen(text, sampleRate, channels, blockFrames, seed, frames, parameterCapacity, AllocateBlock, out WorkletVoice voice, out _error))
                {
                    return -1;
                }

                int free = Voices.IndexOf(null);
                if (0 <= free)
                {
                    Voices[free] = voice;
                    return free;
                }

                Voices.Add(voice);
                return Voices.Count - 1;
            }
            catch (Exception exception)
            {
                _error = exception.GetType().Name;
                return -1;
            }
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_error")]
        public static int CopyError(IntPtr target, int capacity)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(_error);
            int length = Math.Min(bytes.Length, capacity);
            Marshal.Copy(bytes, 0, target, length);
            return length;
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_close")]
        public static void Close(int handle)
        {
            Voices[handle] = null;
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_block")]
        public static IntPtr GetBlock(int handle)
        {
            return Marshal.UnsafeAddrOfPinnedArrayElement(Voices[handle].Block, 0);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_parameter")]
        public static int AddParameter(int handle, IntPtr node, int nodeBytes, IntPtr key, int keyBytes)
        {
            return Voices[handle].AddParameter(new(Marshal.PtrToStringUTF8(node, nodeBytes), Marshal.PtrToStringUTF8(key, keyBytes)));
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_bind")]
        public static void Bind(int handle, int parameter)
        {
            Voices[handle].Bind(parameter);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_expect")]
        public static void ExpectStart(int handle, double frame)
        {
            Voices[handle].ExpectStart((long)frame);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_post")]
        public static void Post(int handle, int parameter, float value)
        {
            Voices[handle].Post(parameter, value);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_drain")]
        public static void Drain(int handle)
        {
            Voices[handle].Drain();
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_restore")]
        public static void Restore(int handle, int parameter, float value)
        {
            Voices[handle].Restore(parameter, value);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_repeat")]
        public static void Repeat(int handle, int parameter, double frame)
        {
            Voices[handle].Repeat(parameter, (long)frame);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_schedule")]
        public static void Schedule(int handle, int parameter, double frame, float value)
        {
            Voices[handle].Schedule(parameter, (long)frame, value);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_reset")]
        public static void Reset(int handle)
        {
            Voices[handle].Reset();
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_render")]
        public static void Render(int handle, int frames)
        {
            Voices[handle].Render(frames);
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_frame")]
        public static double GetFrame(int handle)
        {
            return Voices[handle].Frame;
        }

        [UnmanagedCallersOnly(EntryPoint = "dx_active")]
        public static int IsActive(int handle)
        {
            return Voices[handle].HasActiveSources ? 1 : 0;
        }

        private static float[] AllocateBlock(int samples)
        {
            return GC.AllocateArray<float>(samples, pinned: true);
        }
    }
}
