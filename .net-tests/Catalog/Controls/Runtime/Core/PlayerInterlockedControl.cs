namespace WallstopStudios.DxAudio.Controls
{
    using System;
    using System.Threading;
    using static System.Threading.Interlocked;
    using Atomic = System.Threading.Interlocked;
    using Wide = System.Int64;

    // Test data that nothing compiles or ships: run_checks.py checks that the source checks report each line marked "flagged: <rule>" for that rule, and no other.
    internal sealed class PlayerInterlockedControl
    {
        private delegate long RefLongRead(ref long location);

        private readonly long[] _edges = new long[2];
        private long _long;
        private ulong _ulong;
        private double _double;
        private Wide _alias;
        private Holder _holder;
        private int _int;
        private float _float;
        private object _reference;
        private string _text;
        private IntPtr _pointer;

        internal void BannedForms(ref long parameter)
        {
            long local = 0L;
            _ = Interlocked.Read(ref _long); // flagged: player-interlocked
            _ = Interlocked.Read(ref _ulong); // flagged: player-interlocked
            _ = Interlocked.Exchange(ref _long, 1L); // flagged: player-interlocked
            _ = Interlocked.Exchange(ref _ulong, 1UL); // flagged: player-interlocked
            _ = Interlocked.Exchange(ref _double, 1d); // flagged: player-interlocked
            _ = Interlocked.CompareExchange(ref _long, 2L, 1L); // flagged: player-interlocked
            _ = Interlocked.CompareExchange(ref _ulong, 2UL, 1UL); // flagged: player-interlocked
            _ = Interlocked.CompareExchange(ref _double, 2d, 1d); // flagged: player-interlocked
            _ = Interlocked.Add(ref _long, 1L); // flagged: player-interlocked
            _ = Interlocked.Add(ref _ulong, 1UL); // flagged: player-interlocked
            _ = Interlocked.Increment(ref _long); // flagged: player-interlocked
            _ = Interlocked.Increment(ref _ulong); // flagged: player-interlocked
            _ = Interlocked.Decrement(ref _long); // flagged: player-interlocked
            _ = Interlocked.Decrement(ref _ulong); // flagged: player-interlocked
            _ = Interlocked.And(ref _long, 1L); // flagged: player-interlocked
            _ = Interlocked.And(ref _ulong, 1UL); // flagged: player-interlocked
            _ = Interlocked.Or(ref _long, 1L); // flagged: player-interlocked
            _ = Interlocked.Or(ref _ulong, 1UL); // flagged: player-interlocked
            _ = Interlocked.Read(ref _edges[0]); // flagged: player-interlocked
            _ = Interlocked.Read(ref _alias); // flagged: player-interlocked
            _ = Interlocked.Read(ref _holder.Latest); // flagged: player-interlocked
            _ = Interlocked.Read(ref local); // flagged: player-interlocked
            _ = Interlocked.Read(ref parameter); // flagged: player-interlocked
            _ = global::System.Threading.Interlocked.Read(ref _long); // flagged: player-interlocked
            _ = Atomic.Exchange(ref _long, 3L); // flagged: player-interlocked
            _ = Read(ref _long); // flagged: player-interlocked
            RefLongRead reader = Interlocked.Read; // flagged: player-interlocked
            RefLongRead parenthesized = (Interlocked.Read); // flagged: player-interlocked
            _ = reader(ref _long) + parenthesized(ref _long);
        }

        internal void UnresolvedForms(UnknownUnityType unresolved)
        {
            _ = Interlocked.Exchange(ref _long, unresolved); // flagged: player-interlocked
            _ = Interlocked.Read(ref unresolved); // flagged: player-interlocked
            _ = Interlocked.Exchange(ref unresolved, unresolved); // flagged: player-interlocked
            _ = Interlocked.Exchange(value: 0, location1: ref unresolved); // flagged: player-interlocked
        }

        internal void AllowedForms()
        {
            _ = Interlocked.Exchange(ref _int, 1);
            _ = Interlocked.CompareExchange(ref _int, 2, 1);
            _ = Interlocked.Add(ref _int, 1);
            _ = Interlocked.Increment(ref _int);
            _ = Interlocked.Decrement(ref _int);
            _ = Interlocked.Exchange(ref _float, 1f);
            _ = Interlocked.CompareExchange(ref _float, 2f, 1f);
            _ = Interlocked.Exchange(ref _reference, new object());
            _ = Interlocked.CompareExchange(ref _reference, null, null);
            _ = Interlocked.Exchange(ref _text, "ok");
            _ = Interlocked.Exchange(ref _pointer, IntPtr.Zero);
            Interlocked.MemoryBarrier();
            _ = Shadow.Interlocked.Read(ref _long);
        }

#if UNITY_EDITOR
        internal long EditorOnly()
        {
            return Interlocked.Read(ref _long);
        }
#endif

#if UNITY_EDITOR || !UNITY_5_3_OR_NEWER
        internal long EditorOrCore()
        {
            return Interlocked.Read(ref _long);
        }
#endif

#if !UNITY_WEBGL
        internal long NativePlayer()
        {
            return Interlocked.Read(ref _long); // flagged: player-interlocked
        }
#endif

#if UNITY_ANDROID
        internal long AndroidPlayer()
        {
            return Interlocked.Read(ref _long); // flagged: player-interlocked
        }
#endif

#if UNITY_WEBGL && !UNITY_EDITOR
        internal long WebPlayer()
        {
            return Interlocked.Read(ref _long); // flagged: player-interlocked
        }
#endif

#if !UNITY_EDITOR
        internal long AnyNonEditor()
        {
            return Interlocked.Read(ref _long); // flagged: player-interlocked
        }
#endif

#if DEBUG
        internal long DebugPlayer()
        {
            return Interlocked.Read(ref _long); // flagged: player-interlocked
        }
#endif

#if UNITY_2022_3_OR_NEWER
        internal long ModernPlayer()
        {
            return Interlocked.Read(ref _long); // flagged: player-interlocked
        }
#endif

#if DXMESSAGING_PRESENT
        internal long MessagingPlayer()
        {
            return Interlocked.Read(ref _long); // flagged: player-interlocked
        }
#endif

#if !UNITY_ANDROID && !UNITY_WEBGL
        internal long StandalonePlayer()
        {
            return Interlocked.Read(ref _long); // flagged: player-interlocked
        }
#endif

        private struct Holder
        {
            internal long Latest;
        }
    }

    namespace Shadow
    {
        internal static class Interlocked
        {
            internal static long Read(ref long location)
            {
                return location;
            }
        }
    }
}
