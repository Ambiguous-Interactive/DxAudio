namespace WallstopStudios.DxAudio
{
    using System;
    using System.Collections.Generic;
    using System.Text;

    /// <summary>Every live reason the music is held back, composed into one attenuation.</summary>
    /// <remarks>
    /// Each system ducks and releases on its own and never needs to know what else is active: the music sits
    /// at the most restrictive of all live holds, and releasing one leaves the others in force. A menu opened
    /// during a dialogue stays muffled after the dialogue ends, and comes back up only when both are gone.
    ///
    /// Pure, so the rules are tested against tables of holds rather than by listening.
    /// <c>MusicPlayer</c> reads <see cref="Current"/> and fades toward it.
    /// The stack keeps the storage for its peak number of simultaneous reasons and holders for reuse.
    /// </remarks>
    public sealed class MusicDuckStack
    {
        /// <summary>What every live hold composes to. <see cref="MusicAttenuation.Unattenuated"/> with none.</summary>
        public MusicAttenuation Current { get; private set; } = MusicAttenuation.Unattenuated;

        /// <summary>How many reasons hold the music down.</summary>
        public int ActiveCount => _active.Count;
        private readonly Dictionary<IMusicDuckReason, ReasonHold> _active = new();
        private ReasonHold _free;

        private long _nextId = MusicDuckLease.NoneId + 1;

        public bool IsActive(IMusicDuckReason reason)
        {
            return reason != null && _active.ContainsKey(reason);
        }

        public int HolderCount(IMusicDuckReason reason)
        {
            return reason != null && _active.TryGetValue(reason, out ReasonHold hold) ? hold.holders.Count : 0;
        }

        /// <summary>Whether <paramref name="lease"/> is one of the live holds this stack issued.</summary>
        public bool IsHeld(in MusicDuckLease lease)
        {
            if (!lease.IsValid || !lease.IssuedBy(this) || !_active.TryGetValue(lease.reason, out ReasonHold held))
            {
                return false;
            }

            foreach (Hold holder in held.holders)
            {
                if (holder.id == lease.Id)
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>Holds the music at <paramref name="attenuation"/> for <paramref name="reason"/>.</summary>
        /// <param name="reason">Why. Its <see cref="IMusicDuckReason.Holders"/> decides what a repeat means.</param>
        /// <param name="attenuation">How far down. A repeat of a held reason replaces it.</param>
        /// <param name="holder">
        /// Who holds it, for a <see cref="MusicDuckHolders.Many"/> reason. A destroyed Unity object here is
        /// reclaimed by <see cref="SweepAbandoned"/>, and <see cref="Release(IMusicDuckReason, object)"/>
        /// can release by it.
        /// </param>
        /// <returns>The lease that releases this hold. Invalid when <paramref name="reason"/> is null.</returns>
        public MusicDuckLease Take(IMusicDuckReason reason, MusicAttenuation attenuation, object holder = null)
        {
            if (reason == null)
            {
                return MusicDuckLease.None;
            }

            bool many = reason.Holders == MusicDuckHolders.Many;
            if (!_active.TryGetValue(reason, out ReasonHold held))
            {
                held = _free ?? new ReasonHold();
                _free = held.next;
                held.next = null;
                _active[reason] = held;
            }
            else if (!many && 0 < held.holders.Count)
            {
                // The same state asserted again is the same hold: its id and every lease naming it survive.
                held.attenuation = attenuation;
                _ = Recompose();
                return new MusicDuckLease(held.holders[0].id, reason, this);
            }

            long id = _nextId++;
            held.attenuation = attenuation;
            held.holders.Add(new Hold(id, many ? holder : null));
            _ = Recompose();
            return new MusicDuckLease(id, reason, this);
        }

        /// <summary>Gives up exactly the hold <paramref name="lease"/> names.</summary>
        /// <returns>Whether <see cref="Current"/> changed.</returns>
        public bool Release(in MusicDuckLease lease)
        {
            if (!lease.IsValid || !lease.IssuedBy(this) || !_active.TryGetValue(lease.reason, out ReasonHold held))
            {
                return false;
            }

            List<Hold> holders = held.holders;
            for (int index = 0; index < holders.Count; ++index)
            {
                if (holders[index].id != lease.Id)
                {
                    continue;
                }

                holders.RemoveAt(index);
                DropIfUnheld(lease.reason, held);
                return Recompose();
            }

            return false;
        }

        /// <summary>
        /// Releases <paramref name="reason"/>: the whole of a <see cref="MusicDuckHolders.One"/> reason, or
        /// <paramref name="holder"/>'s hold on a <see cref="MusicDuckHolders.Many"/> one.
        /// </summary>
        /// <returns>Whether <see cref="Current"/> changed.</returns>
        public bool Release(IMusicDuckReason reason, object holder = null)
        {
            if (reason == null || !_active.TryGetValue(reason, out ReasonHold held))
            {
                return false;
            }

            if (reason.Holders != MusicDuckHolders.Many)
            {
                Remove(reason, held);
                return Recompose();
            }

            List<Hold> holders = held.holders;
            for (int index = 0; index < holders.Count; ++index)
            {
                // ReferenceEquals, not ==: a holder announcing its own destruction already equals null.
                if (!ReferenceEquals(holders[index].holder, holder))
                {
                    continue;
                }

                holders.RemoveAt(index);
                DropIfUnheld(reason, held);
                return Recompose();
            }

            return false;
        }

        /// <summary>Releases every hold whose holder was destroyed without releasing it.</summary>
        /// <param name="reclaimed">How many holds were released.</param>
        /// <returns>Whether <see cref="Current"/> changed.</returns>
        public bool SweepAbandoned(out int reclaimed)
        {
            int swept = 0;
            ReasonHold unheld = null;
            foreach (KeyValuePair<IMusicDuckReason, ReasonHold> entry in _active)
            {
                List<Hold> holders = entry.Value.holders;
                for (int index = holders.Count - 1; 0 <= index; --index)
                {
                    if (holders[index].IsAbandoned)
                    {
                        holders.RemoveAt(index);
                        ++swept;
                    }
                }

                // Defer dictionary removals until iteration ends. Link the empty entries themselves.
                if (holders.Count == 0)
                {
                    entry.Value.pendingRemoval = entry.Key;
                    entry.Value.next = unheld;
                    unheld = entry.Value;
                }
            }

            if (unheld == null)
            {
                // Removing one of several holders leaves the reason's attenuation unchanged.
                reclaimed = swept;
                return false;
            }

            while (unheld != null)
            {
                ReasonHold held = unheld;
                unheld = held.next;
                Remove(held.pendingRemoval, held);
            }
            reclaimed = swept;
            return Recompose();
        }

        /// <summary>Releases everything. Returns whether <see cref="Current"/> changed.</summary>
        public bool Clear()
        {
            foreach (KeyValuePair<IMusicDuckReason, ReasonHold> entry in _active)
            {
                Recycle(entry.Value);
            }
            _active.Clear();
            return Recompose();
        }

        /// <summary>
        /// Copies every live hold into the given arrays, one entry per holder, so an overlay can draw them
        /// without building a string of its own.
        /// </summary>
        /// <param name="reasons">The reason of each hold. A hold repeats once per holder of a <see cref="MusicDuckHolders.Many"/> reason.</param>
        /// <param name="holders">Who holds it, or null for a state or an unheld <see cref="MusicDuckHolders.One"/>.</param>
        /// <param name="ids">The hold's id, the same id its lease carries.</param>
        /// <returns>
        /// The number of live holds, which can exceed the entries written when an array is shorter than that.
        /// </returns>
        public int CopyHolds(IMusicDuckReason[] reasons, object[] holders, long[] ids)
        {
            if (reasons == null || holders == null || ids == null)
            {
                return 0;
            }

            int capacity = Math.Min(reasons.Length, Math.Min(holders.Length, ids.Length));
            int written = 0;
            int total = 0;
            foreach (KeyValuePair<IMusicDuckReason, ReasonHold> entry in _active)
            {
                foreach (Hold hold in entry.Value.holders)
                {
                    ++total;
                    if (capacity <= written)
                    {
                        continue;
                    }

                    reasons[written] = entry.Key;
                    holders[written] = hold.holder;
                    ids[written] = hold.id;
                    ++written;
                }
            }

            return total;
        }

        /// <summary>Every live hold, for a diagnostic.</summary>
        public string DescribeHolds()
        {
            if (_active.Count == 0)
            {
                return "Nothing is holding the music back.";
            }

            StringBuilder description = new();
            foreach (KeyValuePair<IMusicDuckReason, ReasonHold> entry in _active)
            {
                foreach (Hold hold in entry.Value.holders)
                {
                    if (0 < description.Length)
                    {
                        _ = description.Append(", ");
                    }

                    _ = description.Append(entry.Key).Append(" #").Append(hold.id);
                    if (hold.holder != null)
                    {
                        string holderName = hold.IsAbandoned ? "a destroyed object" : hold.holder.ToString();
                        _ = description.Append(" held by ").Append(holderName);
                    }
                }
            }

            return $"{Current} held by: {description}.";
        }

        private void DropIfUnheld(IMusicDuckReason reason, ReasonHold held)
        {
            if (held.holders.Count == 0)
            {
                Remove(reason, held);
            }
        }

        private void Remove(IMusicDuckReason reason, ReasonHold held)
        {
            if (_active.Remove(reason))
            {
                Recycle(held);
            }
        }

        private void Recycle(ReasonHold held)
        {
            held.holders.Clear();
            held.pendingRemoval = null;
            held.next = _free;
            _free = held;
        }

        private bool Recompose()
        {
            MusicAttenuation composed = MusicAttenuation.Unattenuated;
            foreach (KeyValuePair<IMusicDuckReason, ReasonHold> entry in _active)
            {
                composed = MusicAttenuation.MostRestrictive(composed, entry.Value.attenuation);
            }

            if (composed.Equals(Current))
            {
                return false;
            }

            Current = composed;
            return true;
        }

        private sealed class ReasonHold
        {
            internal readonly List<Hold> holders = new();
            internal MusicAttenuation attenuation;

            // An empty entry belongs to the pending sweep or the free list, never both.
            internal ReasonHold next;
            internal IMusicDuckReason pendingRemoval;
        }

        private readonly struct Hold
        {
            /// <summary>Whether the holder was a Unity object that has since been destroyed.</summary>
            internal bool IsAbandoned
            {
                get { return UnityObjects.IsDestroyed(holder); }
            }
            public readonly long id;
            public readonly object holder;

            public Hold(long id, object holder)
            {
                this.id = id;
                this.holder = holder;
            }
        }
    }
}
