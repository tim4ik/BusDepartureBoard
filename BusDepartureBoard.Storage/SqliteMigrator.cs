using System.Globalization;
using System.Reflection;
using Microsoft.Data.Sqlite;

namespace BusDepartureBoard.Storage;

/// <summary>
/// Applies the embedded <c>Migrations/NNN_name.sql</c> files in order. The applied version is stored in
/// <c>PRAGMA user_version</c>; each migration runs in its own transaction together with the version bump, so a failure
/// leaves the database at the last good version. Refuses to run against a database newer than this build.
/// </summary>
public static class SqliteMigrator
{
    public static int Migrate(SqliteConnection connection) => Migrate(connection, LoadEmbedded());

    public static int Migrate(SqliteConnection connection, IReadOnlyList<Migration> migrations)
    {
        var latest = migrations.Count == 0 ? 0 : migrations.Max(m => m.Version);
        var current = GetVersion(connection);

        if (current > latest)
        {
            throw new InvalidOperationException(
                $"Database schema version {current} is newer than this build supports ({latest}).");
        }

        foreach (var migration in migrations.Where(m => m.Version > current).OrderBy(m => m.Version))
        {
            using var tx = connection.BeginTransaction();
            using var cmd = connection.CreateCommand();
            cmd.Transaction = tx;
            // PRAGMA cannot be parameterised; Version is an int parsed from the file name.
            cmd.CommandText = migration.Sql + $"\nPRAGMA user_version = {migration.Version.ToString(CultureInfo.InvariantCulture)};";
            cmd.ExecuteNonQuery();
            tx.Commit();
        }

        return GetVersion(connection);
    }

    public static int GetVersion(SqliteConnection connection)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public static IReadOnlyList<Migration> LoadEmbedded()
    {
        var assembly = Assembly.GetExecutingAssembly();
        var list = new List<Migration>();

        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)))
        {
            // Resource names look like BusDepartureBoard.Storage.Migrations.001_initial.sql
            var file = name[..^".sql".Length];
            file = file[(file.LastIndexOf('.') + 1)..];
            var prefix = file.Split('_', 2)[0];
            if (!int.TryParse(prefix, NumberStyles.None, CultureInfo.InvariantCulture, out var version) || version < 1)
            {
                throw new InvalidOperationException($"Migration '{name}' must be named NNN_description.sql with NNN >= 1.");
            }

            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            list.Add(new Migration(version, file, reader.ReadToEnd()));
        }

        var duplicate = list.GroupBy(m => m.Version).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            throw new InvalidOperationException($"More than one migration has version {duplicate.Key}.");
        }

        return list.OrderBy(m => m.Version).ToList();
    }
}

public sealed record Migration(int Version, string Name, string Sql);
