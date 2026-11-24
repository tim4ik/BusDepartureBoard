namespace BusDepartureBoard.Domain;

// Clock: System.TimeProvider, injected everywhere; never DateTime.UtcNow inside Engine.

public interface IPositionSource { IAsyncEnumerable<PingBatch> ReadAsync(CancellationToken ct); }
public interface INetworkProvider { Task<Network> LoadAsync(DateOnly serviceDate, CancellationToken ct); }
public interface ITripMatcher { MatchResult Match(VehiclePing ping, Network net, VehicleTrack? prior); }
public interface IEtaPredictor { IReadOnlyList<StopEta> Predict(TripProgress p, Network net, DateTimeOffset now); }
public interface IPassageSink { void Write(IReadOnlyList<StopPassage> passages); }
public interface IRawArchive { Task AppendAsync(DateTimeOffset fetchedAt, ReadOnlyMemory<byte> body); }
