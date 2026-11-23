using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace BusDepartureBoard.Storage;

/// <summary>
/// Opens connections to the service's one SQLite file and brings its schema up to date. WAL mode lets the evaluation
/// report and the nightly job read while the passage writer (the only writer) commits.
/// </summary>
public sealed class SqliteDatabase
{
    private readonly string _connectionString;

    public SqliteDatabase(IOptions<DatabaseOptions> options)
        : this(options.Value.Path)
    {
    }

    public SqliteDatabase(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default,
            Pooling = true,
        }.ToString();
    }

    public string Path { get; }

    public SqliteConnection Open()
    {
        var directory = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var connection = new SqliteConnection(_connectionString);
        connection.Open();

        using var cmd = connection.CreateCommand();
        // journal_mode is persistent in the file; the others are per connection.
        cmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA busy_timeout = 5000;";
        cmd.ExecuteNonQuery();
        return connection;
    }

    /// <summary>Creates the file if needed and applies pending migrations. Call once at startup. Returns the schema version.</summary>
    public int Migrate()
    {
        using var connection = Open();
        return SqliteMigrator.Migrate(connection);
    }
}
