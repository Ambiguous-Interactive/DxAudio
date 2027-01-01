namespace WallstopStudios.DxAudio.Components
{
    using System;

    /// <summary>Tracks matching occupants and their compound-trigger overlap counts without allocating on warmed transitions.</summary>
    internal sealed class TriggerZoneState<TOccupant>
        where TOccupant : class
    {
        private const int InitialCapacity = 4;

        public int Count => _count;

        public bool IsOccupied => 0 < _count;

        private Entry[] _entries = new Entry[InitialCapacity];
        private int _count;

        public static bool MatchesLayer(int layer, int layerMask)
        {
            return 0 <= layer && layer < 32 && ((1 << layer) & layerMask) != 0;
        }

        public bool Contains(TOccupant occupant)
        {
            if (ReferenceEquals(occupant, null))
            {
                return false;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (ReferenceEquals(_entries[index].occupant, occupant))
                {
                    return true;
                }
            }

            return false;
        }

        public bool TryEnter(TOccupant occupant, out bool becameOccupied, out bool isNewOccupant)
        {
            if (ReferenceEquals(occupant, null))
            {
                becameOccupied = false;
                isNewOccupant = false;
                return false;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (ReferenceEquals(_entries[index].occupant, occupant))
                {
                    ++_entries[index].overlapCount;
                    becameOccupied = false;
                    isNewOccupant = false;
                    return true;
                }
            }

            bool wasEmpty = _count == 0;
            int capacity = _entries.Length;
            if (_count == capacity)
            {
                Array.Resize(ref _entries, capacity * 2);
            }

            _entries[_count++] = new Entry { occupant = occupant, overlapCount = 1 };
            becameOccupied = wasEmpty;
            isNewOccupant = true;
            return true;
        }

        public bool TryExit(TOccupant occupant, out bool becameEmpty)
        {
            if (ReferenceEquals(occupant, null))
            {
                becameEmpty = false;
                return false;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (!ReferenceEquals(_entries[index].occupant, occupant))
                {
                    continue;
                }

                int remaining = _entries[index].overlapCount - 1;
                if (0 < remaining)
                {
                    _entries[index].overlapCount = remaining;
                    becameEmpty = false;
                    return true;
                }

                --_count;
                _entries[index] = _entries[_count];
                _entries[_count] = new();
                becameEmpty = _count == 0;
                return true;
            }

            becameEmpty = false;
            return false;
        }

        public bool PruneInactive(Func<TOccupant, bool> isActive, out bool becameEmpty)
        {
            if (_count == 0 || isActive == null)
            {
                becameEmpty = false;
                return false;
            }

            bool removedAny = false;
            for (int index = _count - 1; 0 <= index; --index)
            {
                if (isActive(_entries[index].occupant))
                {
                    continue;
                }

                --_count;
                _entries[index] = _entries[_count];
                _entries[_count] = new();
                removedAny = true;
            }

            becameEmpty = removedAny && _count == 0;
            return removedAny;
        }

        public void CapOverlapCount(TOccupant occupant, int maxOverlaps)
        {
            if (ReferenceEquals(occupant, null) || maxOverlaps <= 0)
            {
                return;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (ReferenceEquals(_entries[index].occupant, occupant))
                {
                    if (maxOverlaps < _entries[index].overlapCount)
                    {
                        _entries[index].overlapCount = maxOverlaps;
                    }

                    return;
                }
            }
        }

        public bool ReconcileOverlaps(Func<TOccupant, int> maxOverlapsForOccupant, out bool becameEmpty)
        {
            if (_count == 0 || maxOverlapsForOccupant == null)
            {
                becameEmpty = false;
                return false;
            }

            bool removedAny = false;
            for (int index = _count - 1; 0 <= index; --index)
            {
                int allowed = maxOverlapsForOccupant(_entries[index].occupant);
                if (allowed <= 0)
                {
                    --_count;
                    _entries[index] = _entries[_count];
                    _entries[_count] = new();
                    removedAny = true;
                }
                else if (allowed < _entries[index].overlapCount)
                {
                    _entries[index].overlapCount = allowed;
                }
            }

            becameEmpty = removedAny && _count == 0;
            return removedAny;
        }

        public bool Clear()
        {
            if (_count == 0)
            {
                return false;
            }

            Array.Clear(_entries, 0, _count);
            _count = 0;
            return true;
        }

        private struct Entry
        {
            public TOccupant occupant;
            public int overlapCount;
        }
    }
}
