namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;

    /// <summary>
    /// Which music is wanted now: the current context's, unless one or more overrides are stacked above it.
    /// </summary>
    /// <remarks>
    /// A boss fight, an elevator or a cutscene plays its own music and then hands back. Holding each override as a
    /// lease on a LIFO stack means only its holder can end it, releasing the top override returns to the previous
    /// live override (or the context when empty), and releasing a buried lease removes it without disturbing what
    /// currently plays. Setting a new context clears all overrides, because a context change is a new scene of play
    /// and overrides belong to the one they were taken in.
    /// </remarks>
    /// <typeparam name="TTrack">What a selection is. <c>MusicPlayer</c> uses <c>MusicTrack</c>.</typeparam>
    internal sealed class MusicOverride<TTrack> : IMusicOverrideIssuer
        where TTrack : class
    {
        private const int InitialCapacity = 8;

        /// <summary>The music wanted now: the topmost live override when there is one, otherwise the context's.</summary>
        /// <remarks>Destroyed override tracks no longer count and are skipped down to the next live override or the context.</remarks>
        public TTrack Current
        {
            get
            {
                for (int index = _count - 1; 0 <= index; --index)
                {
                    TTrack track = _stack[index].track;
                    if (!UnityObjects.IsGone(track))
                    {
                        return track;
                    }
                }

                return _contextTrack;
            }
        }

        public TTrack ContextTrack => _contextTrack;

        public bool IsOverridden => 0 < _count;

        internal int Depth => _count;

        internal Action<TTrack, TTrack> OnEquivalentTrack { private get; set; }

        internal Action OnSelectionReleased { private get; set; }

        private readonly IEqualityComparer<TTrack> _sameMusic;
        private readonly Action<TTrack> _onSelectionChanged;
        private readonly Func<TTrack, bool> _isPlayable;

        private TTrack _contextTrack;
        private OverrideEntry[] _stack = new OverrideEntry[InitialCapacity];
        private int _count;
        private TTrack _announced;
        private long _nextId = MusicOverrideLease.NoneId + 1;

        /// <param name="onSelectionChanged">Called with the newly wanted music whenever it changes.</param>
        /// <param name="sameMusic">
        /// Whether two selections are the same music. A change between two that are equal is not a change.
        /// Defaults to <see cref="EqualityComparer{T}.Default"/>.
        /// </param>
        /// <param name="isPlayable">
        /// Whether a track has something to play. <see cref="Take"/> refuses one it rejects, rather than hold an
        /// override that plays silence while it reports that it holds the music. Defaults to every track.
        /// </param>
        public MusicOverride(Action<TTrack> onSelectionChanged = null, IEqualityComparer<TTrack> sameMusic = null, Func<TTrack, bool> isPlayable = null)
        {
            _onSelectionChanged = onSelectionChanged;
            _sameMusic = sameMusic ?? EqualityComparer<TTrack>.Default;
            _isPlayable = isPlayable;
        }

        /// <summary>Sets the context's music and clears all stacked overrides.</summary>
        /// <returns>Whether the wanted music changed.</returns>
        public bool SetContextTrack(TTrack track)
        {
            _contextTrack = track;
            if (0 < _count)
            {
                Array.Clear(_stack, 0, _count);
                _count = 0;
            }

            return Publish();
        }

        /// <summary>Plays <paramref name="track"/> over the context and any earlier overrides until the lease is released.</summary>
        /// <returns>The lease, or an invalid one when <paramref name="track"/> is null, destroyed or not playable.</returns>
        public MusicOverrideLease Take(TTrack track)
        {
            return Take(track, out _);
        }

        /// <summary>Ends the override <paramref name="lease"/> names, whether it sits on top or buried in the stack.</summary>
        /// <returns>Whether the wanted music changed.</returns>
        public bool Release(in MusicOverrideLease lease)
        {
            if (!lease.IsValid || !lease.IssuedBy(this))
            {
                return false;
            }

            int found = -1;
            for (int index = _count - 1; 0 <= index; --index)
            {
                if (_stack[index].id == lease.Id)
                {
                    found = index;
                    break;
                }
            }

            if (found < 0)
            {
                return false;
            }

            int last = _count - 1;
            for (int move = found; move < last; ++move)
            {
                _stack[move] = _stack[move + 1];
            }

            _stack[last] = new();
            _count = last;
            return Publish(fromRelease: true, releasedTop: found == last);
        }

        /// <summary>Whether <paramref name="lease"/> is still live in this override stack with a live track.</summary>
        public bool IsHeld(in MusicOverrideLease lease)
        {
            if (!lease.IsValid || !lease.IssuedBy(this))
            {
                return false;
            }

            for (int index = _count - 1; 0 <= index; --index)
            {
                if (_stack[index].id == lease.Id)
                {
                    return !UnityObjects.IsGone(_stack[index].track);
                }
            }

            return false;
        }

        internal TTrack GetEntryTrack(int index)
        {
            return _stack[index].track;
        }

        internal MusicOverrideLease Take(TTrack track, out bool changed)
        {
            if (UnityObjects.IsGone(track) || (_isPlayable != null && !_isPlayable(track)))
            {
                changed = false;
                return MusicOverrideLease.None;
            }

            // A callback can take another override. Each caller must receive its own lease.
            int capacity = _stack.Length;
            if (_count == capacity)
            {
                Array.Resize(ref _stack, capacity * 2);
            }

            long id = _nextId++;
            _stack[_count++] = new OverrideEntry { id = id, track = track };
            MusicOverrideLease lease = new(id, this);
            try
            {
                changed = Publish();
                return lease;
            }
            catch
            {
                // The caller cannot dispose a lease it never received. Another callback may already have changed the stack.
                lease.Dispose();
                throw;
            }
        }

        /// <summary>Announces <see cref="Current"/> when it is other music than was last announced.</summary>
        /// <remarks>
        /// It compares with the last announcement, not with <see cref="Current"/> before the change, because
        /// <see cref="Current"/> also changes with no call here: when an override track is destroyed. Its
        /// release must still hand the music back to the next live override or the context.
        /// </remarks>
        private bool Publish(bool fromRelease = false, bool releasedTop = false)
        {
            TTrack previous = _announced;
            TTrack current = Current;
            bool unchanged = previous == null ? current == null : current != null && _sameMusic.Equals(previous, current);
            if (unchanged)
            {
                if (fromRelease && releasedTop)
                {
                    OnSelectionReleased?.Invoke();
                }

                if (!ReferenceEquals(previous, current))
                {
                    _announced = current;
                    OnEquivalentTrack?.Invoke(previous, current);
                }

                return false;
            }

            if (fromRelease)
            {
                OnSelectionReleased?.Invoke();
            }

            _announced = current;
            _onSelectionChanged?.Invoke(current);
            return true;
        }

        private struct OverrideEntry
        {
            public long id;
            public TTrack track;
        }
    }

    internal interface IMusicOverrideIssuer
    {
        bool Release(in MusicOverrideLease lease);
    }

    /// <summary>A claim on the music, handed back by <c>MusicPlayer.Override</c>.</summary>
    /// <remarks>
    /// Disposable, unlike <see cref="MusicDuckLease"/>, because an override is often scoped: a
    /// <c>using</c> around a cutscene ends it however the cutscene ends.
    /// </remarks>
    public readonly struct MusicOverrideLease : IDisposable, IEquatable<MusicOverrideLease>
    {
        internal const long NoneId = 0;

        public static readonly MusicOverrideLease None = new();

        public bool IsValid => _id != NoneId && _issuer != null;

        internal long Id => _id;

        private readonly long _id;
        private readonly IMusicOverrideIssuer _issuer;

        internal MusicOverrideLease(long id, IMusicOverrideIssuer issuer)
        {
            _id = id;
            _issuer = issuer;
        }

        public void Dispose()
        {
            _ = _issuer?.Release(this);
        }

        public bool Equals(MusicOverrideLease other)
        {
            return _id == other._id && ReferenceEquals(_issuer, other._issuer);
        }

        public override bool Equals(object obj)
        {
            return obj is MusicOverrideLease other && Equals(other);
        }

        public override int GetHashCode()
        {
            DxAudioHashCode hash = new();
            hash.Add(_id);
            hash.AddReference(_issuer);
            return hash.ToHashCode();
        }

        public override string ToString()
        {
            return IsValid ? $"music override #{_id}" : "no override";
        }

        internal bool IssuedBy(IMusicOverrideIssuer issuer)
        {
            return ReferenceEquals(_issuer, issuer);
        }
    }
}
