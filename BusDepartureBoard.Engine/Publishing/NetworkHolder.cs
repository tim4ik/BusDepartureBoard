using BusDepartureBoard.Domain;

namespace BusDepartureBoard.Engine.Publishing;

/// <summary>The current immutable <see cref="Network"/>, published by the engine and read lock-free by the API.</summary>
public sealed class NetworkHolder
{
    private Network? _current;

    public Network? Current => Volatile.Read(ref _current);

    public void Publish(Network network) => Volatile.Write(ref _current, network);
}
