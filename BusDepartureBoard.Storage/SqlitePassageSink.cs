using System.Globalization;
using BusDepartureBoard.Domain;
using Microsoft.Data.Sqlite;

namespace BusDepartureBoard.Storage;

/// <summary>
/// Writes passages to <c>stop_passages</c> in one transaction per batch. Called only from the passage writer, which is
/// the single writer, so slow I/O never blocks a tick.
/// </summary>
public sealed class SqlitePassageSink(SqliteDatabase database) : IPassageSink
{
    private const string InsertSql = """
        INSERT INTO stop_passages (trip_id, service_date, operator, vehicle_ref, stop_atco, stop_index, passed_at_ms, interpolated)
        VALUES ($trip, $date, $op, $vehicle, $stop, $index, $passed, $interp);
        """;

    public void Write(IReadOnlyList<StopPassage> passages)
    {
        if (passages.Count == 0)
        {
            return;
        }

        using var connection = database.Open();
        using var tx = connection.BeginTransaction();
        using var cmd = connection.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = InsertSql;

        var trip = cmd.Parameters.Add("$trip", SqliteType.Text);
        var date = cmd.Parameters.Add("$date", SqliteType.Text);
        var op = cmd.Parameters.Add("$op", SqliteType.Text);
        var vehicle = cmd.Parameters.Add("$vehicle", SqliteType.Text);
        var stop = cmd.Parameters.Add("$stop", SqliteType.Text);
        var index = cmd.Parameters.Add("$index", SqliteType.Integer);
        var passed = cmd.Parameters.Add("$passed", SqliteType.Integer);
        var interp = cmd.Parameters.Add("$interp", SqliteType.Integer);

        foreach (var p in passages)
        {
            trip.Value = p.Trip.TripId;
            date.Value = p.Trip.ServiceDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            op.Value = p.Vehicle.Operator;
            vehicle.Value = p.Vehicle.VehicleRef;
            stop.Value = p.StopAtcoCode;
            index.Value = p.StopIndex is { } i ? i : DBNull.Value;
            passed.Value = p.PassedAt.ToUnixTimeMilliseconds();
            interp.Value = p.Interpolated ? 1 : 0;
            cmd.ExecuteNonQuery();
        }

        tx.Commit();
    }
}
