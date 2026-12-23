using System.Runtime.CompilerServices;

namespace Doryn.PostHorizon.W1B_TurnBuffer;

/// <summary>Sixteen stamped events stored inline: the ring's storage, with no array behind it.</summary>
[InlineArray(EventRing.Capacity)]
internal struct EventSlots
{
    private StampedEvent _first;
}

/// <summary>
/// A fixed ring of the newest <see cref="Capacity"/> events. A push past the capacity overwrites the oldest event; it
/// throws nothing and allocates nothing. Sequence numbers count every push since the last <see cref="Clear"/>, so an
/// event that was overwritten is known to be gone rather than read stale.
/// </summary>
public struct EventRing
{
    public const int Capacity = 16;

    private EventSlots _slots;
    private long _pushed;

    /// <summary>Every event pushed since the last clear, retained or not.</summary>
    public readonly long Pushed => _pushed;

    /// <summary>How many events the ring holds: the newest ones, at most <see cref="Capacity"/>.</summary>
    public readonly int Count => _pushed < Capacity ? (int)_pushed : Capacity;

    /// <summary>The sequence number of the oldest event still held (equal to <see cref="Pushed"/> when empty).</summary>
    public readonly long OldestSeq => _pushed - Count;

    /// <summary>Stores an event for a frame and returns its sequence number.</summary>
    public long Push(in TurnEvent e, int frame)
    {
        long seq = _pushed;
        _slots[(int)(seq % Capacity)] = new StampedEvent(seq, frame, e);
        _pushed = seq + 1;
        return seq;
    }

    /// <summary>The event with this sequence number, if the ring still holds it.</summary>
    public readonly bool TryGet(long seq, out StampedEvent stamped)
    {
        if (seq >= OldestSeq && seq < _pushed)
        {
            stamped = _slots[(int)(seq % Capacity)];
            return true;
        }
        stamped = default;
        return false;
    }

    /// <summary>The i-th event held, from the oldest (0) to the newest (<see cref="Count"/> - 1).</summary>
    public readonly StampedEvent this[int i] =>
        i >= 0 && i < Count ? _slots[(int)((OldestSeq + i) % Capacity)] : throw new ArgumentOutOfRangeException(nameof(i), i, $"the ring holds {Count} events");

    /// <summary>Forgets every event and restarts the sequence numbers at 0.</summary>
    public void Clear()
    {
        _slots = default;
        _pushed = 0;
    }
}
