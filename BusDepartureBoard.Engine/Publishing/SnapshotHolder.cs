using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Publishing;

/// <summary>Publish by swapping one reference; readers (API handlers) never lock.</summary>
public sealed class SnapshotHolder
{
    private DepartureSnapshot _current = DepartureSnapshot.Empty;

    public DepartureSnapshot Current => Volatile.Read(ref _current);

    public void Publish(DepartureSnapshot snapshot) => Volatile.Write(ref _current, snapshot);
}
