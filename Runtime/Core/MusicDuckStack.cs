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
    internal sealed class MusicDuckStack
    {
        /// <summary>What every live hold composes to. <see cref="MusicAttenuation.Unattenuated"/> with none.</summary>
        public MusicAttenuation Current { get; private set; } = MusicAttenuation.Unattenuated;

        /// <summary>How many reasons hold the music down.</summary>
        public int ActiveCount => _active.Count;
        private readonly Dictionary<IMusicDuckReason, ReasonHold> _active = new();

        // Separate pools let the same holders move between reasons without growing a second list.
        private ReasonHold _freeReasons;
        private Hold _freeHolds;

        private long _nextId = MusicDuckLease.NoneId + 1;

        public bool IsActive(IMusicDuckReason reason)
        {
            return reason != null && _active.ContainsKey(reason);
        }

        public int HolderCount(IMusicDuckReason reason)
        {
            return reason != null && _active.TryGetValue(reason, out ReasonHold hold) ? hold.count : 0;
        }

        /// <summary>Whether <paramref name="lease"/> is one of the live holds this stack issued.</summary>
        public bool IsHeld(in MusicDuckLease lease)
        {
            if (!lease.IsValid || !lease.IssuedBy(this) || !_active.TryGetValue(lease.reason, out ReasonHold held))
            {
                return false;
            }

            for (Hold holder = held.first; holder != null; holder = holder.next)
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
                held = _freeReasons ?? new ReasonHold();
                _freeReasons = held.next;
                held.next = null;
                _active[reason] = held;
            }
            else if (!many && held.first != null)
            {
                // The same state asserted again is the same hold: its id and every lease naming it survive.
                held.attenuation = attenuation;
                _ = Recompose();
                return new MusicDuckLease(held.first.id, reason, this);
            }

            long id = _nextId++;
            held.attenuation = attenuation;
            Hold claim = _freeHolds ?? new Hold();
            _freeHolds = claim.next;
            claim.next = null;
            claim.id = id;
            claim.holder = many ? holder : null;

            // Release by holder takes the oldest match, even after another hold was recycled.
            if (held.last == null)
            {
                held.first = claim;
            }
            else
            {
                held.last.next = claim;
            }
            held.last = claim;
            ++held.count;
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

            return ReleaseHold(lease.reason, held, lease.Id, null);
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

            return ReleaseHold(reason, held, MusicDuckLease.NoneId, holder);
        }

        /// <summary>Releases every hold whose holder was destroyed without releasing it.</summary>
        /// <param name="reclaimed">How many holds were released.</param>
        /// <returns>Whether <see cref="Current"/> changed.</returns>
        public bool SweepAbandoned(out int reclaimed)
        {
            int swept = 0;
            ReasonHold unheld = null;
            ReasonHold lastUnheld = null;
            foreach (KeyValuePair<IMusicDuckReason, ReasonHold> entry in _active)
            {
                Hold previous = null;
                Hold current = entry.Value.first;
                while (current != null)
                {
                    Hold next = current.next;
                    if (current.IsAbandoned)
                    {
                        Unlink(entry.Value, previous, current);
                        ++swept;
                    }
                    else
                    {
                        previous = current;
                    }
                    current = next;
                }

                // Defer removals until enumeration ends. Keep the old removal order for CopyHolds.
                if (entry.Value.first == null)
                {
                    entry.Value.pendingRemoval = entry.Key;
                    entry.Value.next = null;
                    if (lastUnheld == null)
                    {
                        unheld = entry.Value;
                    }
                    else
                    {
                        lastUnheld.next = entry.Value;
                    }
                    lastUnheld = entry.Value;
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
                total += entry.Value.count;
                for (Hold hold = entry.Value.first; hold != null && written < capacity; hold = hold.next)
                {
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
                for (Hold hold = entry.Value.first; hold != null; hold = hold.next)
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

        private bool ReleaseHold(IMusicDuckReason reason, ReasonHold held, long id, object holder)
        {
            Hold previous = null;
            for (Hold claim = held.first; claim != null; claim = claim.next)
            {
                // A destroyed Unity object still has a distinct reference.
                bool matches = id == MusicDuckLease.NoneId ? ReferenceEquals(claim.holder, holder) : claim.id == id;
                if (!matches)
                {
                    previous = claim;
                    continue;
                }

                Unlink(held, previous, claim);
                if (held.first != null)
                {
                    return false;
                }

                Remove(reason, held);
                return Recompose();
            }
            return false;
        }

        private void Unlink(ReasonHold held, Hold previous, Hold claim)
        {
            if (previous == null)
            {
                held.first = claim.next;
            }
            else
            {
                previous.next = claim.next;
            }
            if (claim == held.last)
            {
                held.last = previous;
            }
            --held.count;
            claim.holder = null;
            claim.next = _freeHolds;
            _freeHolds = claim;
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
            while (held.first != null)
            {
                Unlink(held, null, held.first);
            }
            held.pendingRemoval = null;
            held.next = _freeReasons;
            _freeReasons = held;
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
            internal Hold first;
            internal Hold last;
            internal int count;
            internal MusicAttenuation attenuation;

            // An empty entry belongs to the pending sweep or the free list, never both.
            internal ReasonHold next;
            internal IMusicDuckReason pendingRemoval;
        }

        private sealed class Hold
        {
            /// <summary>Whether the holder was a Unity object that has since been destroyed.</summary>
            internal bool IsAbandoned
            {
                get { return UnityObjects.IsDestroyed(holder); }
            }
            internal long id;
            internal object holder;
            internal Hold next;
        }
    }
}
