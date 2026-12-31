namespace WallstopStudios.DxAudio.Components
{
    using System;

    /// <summary>Tracks matching occupants inside a trigger zone without allocating on warmed enter, prune, or exit transitions.</summary>
    internal sealed class TriggerZoneState<TOccupant>
        where TOccupant : class
    {
        private const int InitialCapacity = 4;

        public int Count => _count;

        public bool IsOccupied => 0 < _count;

        private TOccupant[] _occupants = new TOccupant[InitialCapacity];
        private int _count;

        public static bool MatchesLayer(int layer, int layerMask)
        {
            return 0 <= layer && layer < 32 && ((1 << layer) & layerMask) != 0;
        }

        public bool TryEnter(TOccupant occupant, out bool becameOccupied)
        {
            if (ReferenceEquals(occupant, null))
            {
                becameOccupied = false;
                return false;
            }

            for (int index = 0; index < _count; ++index)
            {
                if (ReferenceEquals(_occupants[index], occupant))
                {
                    becameOccupied = false;
                    return false;
                }
            }

            bool wasEmpty = _count == 0;
            int capacity = _occupants.Length;
            if (_count == capacity)
            {
                Array.Resize(ref _occupants, capacity * 2);
            }

            _occupants[_count++] = occupant;
            becameOccupied = wasEmpty;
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
                if (!ReferenceEquals(_occupants[index], occupant))
                {
                    continue;
                }

                --_count;
                _occupants[index] = _occupants[_count];
                _occupants[_count] = null;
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
                if (isActive(_occupants[index]))
                {
                    continue;
                }

                --_count;
                _occupants[index] = _occupants[_count];
                _occupants[_count] = null;
                removedAny = true;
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

            Array.Clear(_occupants, 0, _count);
            _count = 0;
            return true;
        }
    }
}
