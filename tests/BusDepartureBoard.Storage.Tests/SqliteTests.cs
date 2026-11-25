using BusDepartureBoard.Domain;
using Microsoft.Data.Sqlite;

namespace BusDepartureBoard.Storage.Tests;

public sealed class SqliteTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "busdepartureboard-tests-" + Guid.NewGuid().ToString("N"));
    private readonly SqliteDatabase _db;

    public SqliteTests() => _db = new SqliteDatabase(Path.Combine(_dir, "nested", "test.db"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private long Scalar(string sql)
    {
        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    [Fact]
    public void Migrate_creates_the_file_and_tables_and_sets_the_version()
    {
        var version = _db.Migrate();

        Assert.True(version >= 1);
        Assert.True(File.Exists(_db.Path));
        Assert.Equal(1, Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'stop_passages'"));
        Assert.Equal(1, Scalar("SELECT count(*) FROM sqlite_master WHERE name = 'predictions'"));
    }

    [Fact]
    public void Migrate_is_idempotent()
    {
        var first = _db.Migrate();
        var second = _db.Migrate();

        Assert.Equal(first, second);
    }

    [Fact]
    public void Database_uses_wal_mode()
    {
        _db.Migrate();

        using var c = _db.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode;";
        Assert.Equal("wal", cmd.ExecuteScalar());
    }

    [Fact]
    public void Embedded_migrations_are_numbered_without_gaps_or_duplicates()
    {
        var versions = SqliteMigrator.LoadEmbedded().Select(m => m.Version).ToArray();

        Assert.NotEmpty(versions);
        Assert.Equal(Enumerable.Range(1, versions.Length), versions);
    }

    [Fact]
    public void A_failing_migration_rolls_back_and_keeps_the_previous_version()
    {
        using var c = _db.Open();
        var migrations = new[]
        {
            new Migration(1, "one", "CREATE TABLE a (x INTEGER);"),
            new Migration(2, "two", "CREATE TABLE b (x INTEGER); CREATE TABLE a (x INTEGER);"), // fails: a exists
        };

        Assert.ThrowsAny<SqliteException>(() => SqliteMigrator.Migrate(c, migrations));

        Assert.Equal(1, SqliteMigrator.GetVersion(c));
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT count(*) FROM sqlite_master WHERE name = 'b'";
        Assert.Equal(0L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public void Migrate_refuses_a_database_newer_than_the_build()
    {
        using var c = _db.Open();
        using (var cmd = c.CreateCommand())
        {
            cmd.CommandText = "PRAGMA user_version = 999;";
            cmd.ExecuteNonQuery();
        }

        Assert.Throws<InvalidOperationException>(() => SqliteMigrator.Migrate(c));
    }

    [Fact]
    public void Sink_writes_a_batch_of_passages()
    {
        _db.Migrate();
        var sink = new SqlitePassageSink(_db);
        var trip = new TripRef("bods:1", new DateOnly(2026, 11, 25));
        var at = new DateTimeOffset(2026, 11, 25, 8, 14, 30, TimeSpan.Zero);

        sink.Write(
        [
            new StopPassage(trip, new VehicleId("FYOR", "v1"), "3290YK0001", at, Interpolated: true),
            new StopPassage(trip, new VehicleId("FYOR", "v1"), "3290YK0002", at.AddMinutes(2), Interpolated: false),
        ]);

        Assert.Equal(2, Scalar("SELECT count(*) FROM stop_passages"));
        Assert.Equal(at.ToUnixTimeMilliseconds(), Scalar("SELECT passed_at_ms FROM stop_passages WHERE stop_atco = '3290YK0001'"));
        Assert.Equal(1, Scalar("SELECT interpolated FROM stop_passages WHERE stop_atco = '3290YK0001'"));
        Assert.Equal(0, Scalar("SELECT interpolated FROM stop_passages WHERE stop_atco = '3290YK0002'"));
    }

    [Fact]
    public void Sink_keeps_the_stop_index_that_tells_two_calls_at_one_stop_apart()
    {
        _db.Migrate();
        var trip = new TripRef("bods:loop", new DateOnly(2026, 11, 25));
        var at = new DateTimeOffset(2026, 11, 25, 8, 0, 0, TimeSpan.Zero);
        var vehicle = new VehicleId("FYOR", "v1");

        new SqlitePassageSink(_db).Write(
        [
            new StopPassage(trip, vehicle, "3290YK0001", at, Interpolated: false, StopIndex: 0),
            new StopPassage(trip, vehicle, "3290YK0001", at.AddMinutes(20), Interpolated: false, StopIndex: 9),
            new StopPassage(trip, vehicle, "3290YK0002", at.AddMinutes(5), Interpolated: false),
        ]);

        Assert.Equal(9, Scalar("SELECT stop_index FROM stop_passages WHERE passed_at_ms = " + at.AddMinutes(20).ToUnixTimeMilliseconds()));
        Assert.Equal(1, Scalar("SELECT count(*) FROM stop_passages WHERE stop_index IS NULL"));
    }

    [Fact]
    public void Predictions_accept_every_source_the_api_sends()
    {
        _db.Migrate();

        foreach (var source in new[] { "live", "inferred", "schedule" })
        {
            Scalar("INSERT INTO predictions (made_at_ms, trip_id, service_date, stop_atco, predicted_at_ms, horizon_seconds, source) " +
                $"VALUES (0, 't', '2026-11-25', 's', 0, 0, '{source}'); SELECT changes();");
        }

        Assert.Equal(3, Scalar("SELECT count(*) FROM predictions"));
    }

    [Fact]
    public void Sink_ignores_an_empty_batch()
    {
        _db.Migrate();

        new SqlitePassageSink(_db).Write([]);

        Assert.Equal(0, Scalar("SELECT count(*) FROM stop_passages"));
    }
}
