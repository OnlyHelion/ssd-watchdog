using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;

namespace SsdWatchdog.Persistence;

/// <summary>
/// The SQLite rollup store (ticket #6): append-only rollups with the spec's
/// retention windows, under %LOCALAPPDATA%\SSD Watchdog (per-user, non-
/// roaming, no admin - a growing multi-MB database must never roam).
///
/// Design (ticket-6 exploration notes, Area 2):
///   - WITHOUT ROWID tables with integer time-bucket PKs: compact, and
///     retention deletes are cheap PK-range scans.
///   - WAL + synchronous=NORMAL: readers never block the single writer; a
///     power loss may lose the last transactions but never corrupts the
///     database - the right trade for telemetry.
///   - auto_vacuum=INCREMENTAL: retention deletes free pages that later
///     inserts reuse; reclamation is a bounded incremental_vacuum, never a
///     heavy full VACUUM (a full VACUUM rewrites the whole database and
///     fights the self-footprint goal).
///   - One long-lived connection, every operation under a lock: ADO.NET
///     connections are not for concurrent multi-threaded use, and the only
///     callers are the monitor loop's background thread plus shutdown.
///   - Batched commits: the recorder's flush cycle lands as ONE transaction
///     (per-transaction overhead dominates SQLite insert cost).
///
/// "Append-only" applies to the rollup tables: INSERTs only, the retention
/// DELETEs being the sole other writes. drive_days UPSERTs the running daily
/// total (same row, updated as the day progresses - still no deletes), and
/// incidents legitimately UPDATE on dismiss (ticket #7/#8 will wire that;
/// the table exists now so history has somewhere to live).
///
/// Thin adapter: NO dedicated unit-test surface in v1 (spec: Testing
/// Decisions - engine-seam-only); verified by the documented manual run
/// (record, terminate, relaunch, rows accumulate) instead.
/// </summary>
public sealed class SqliteRollupStore : IRollupStore, IDisposable
{
    /// <summary>The schema's migration counter (PRAGMA user_version).</summary>
    private const int SchemaVersion = 1;

    private readonly PersistenceConfig _config;
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    public SqliteRollupStore(string databasePath, PersistenceConfig config)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        DatabasePath = databasePath ?? throw new ArgumentNullException(nameof(databasePath));

        var directory = Path.GetDirectoryName(databasePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        _connection = new SqliteConnection($"Data Source={databasePath}");
        try
        {
            _connection.Open();
            ApplyPragmas();
            CreateSchema();
        }
        catch
        {
            _connection.Dispose();
            throw;
        }
    }

    /// <summary>The database file this store uses (for diagnostics and manual verification).</summary>
    public string DatabasePath { get; }

    /// <summary>
    /// The production location: %LOCALAPPDATA%\SSD Watchdog\ssd-watchdog.db -
    /// per-user (no elevation), non-roaming (a multi-MB database must not
    /// follow the user across machines).
    /// </summary>
    public static string GetDefaultDatabasePath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "SSD Watchdog",
            "ssd-watchdog.db");

    public void CommitRollups(IReadOnlyList<ProcessMinuteRollup> processRows, IReadOnlyList<DriveDayRollup> driveRows)
    {
        lock (_gate)
        {
            using var transaction = _connection.BeginTransaction();

            if (processRows.Count > 0)
            {
                using var command = Prepare(
                    transaction,
                    """
                    INSERT INTO process_minutes (minute_utc, process_name, write_bytes)
                    VALUES ($minute, $process, $bytes)
                    """);

                var minute = command.Parameters.Add("$minute", SqliteType.Integer);
                var process = command.Parameters.Add("$process", SqliteType.Text);
                var bytes = command.Parameters.Add("$bytes", SqliteType.Integer);

                foreach (var row in processRows)
                {
                    minute.Value = row.MinuteUtc;
                    process.Value = row.ProcessName;
                    bytes.Value = row.WriteBytes;
                    command.ExecuteNonQuery();
                }
            }

            if (driveRows.Count > 0)
            {
                using var command = Prepare(
                    transaction,
                    """
                    INSERT INTO drive_days (day_utc, drive_key, write_bytes)
                    VALUES ($day, $drive, $bytes)
                    ON CONFLICT (day_utc, drive_key) DO UPDATE SET write_bytes = excluded.write_bytes
                    """);

                var day = command.Parameters.Add("$day", SqliteType.Integer);
                var drive = command.Parameters.Add("$drive", SqliteType.Text);
                var bytes = command.Parameters.Add("$bytes", SqliteType.Integer);

                foreach (var row in driveRows)
                {
                    day.Value = row.DayUtc;
                    drive.Value = row.Drive;
                    bytes.Value = row.WriteBytes;
                    command.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }
    }

    public void RecordSmartHourly(SmartHourlySample sample)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO smart_hourly
                    (hour_utc, drive_key, percentage_used, data_units_written, smart_passed, temperature_c, power_on_hours)
                VALUES ($hour, $drive, $used, $units, $passed, $temp, $powerOn)
                ON CONFLICT (hour_utc, drive_key) DO UPDATE SET
                    percentage_used = excluded.percentage_used,
                    data_units_written = excluded.data_units_written,
                    smart_passed = excluded.smart_passed,
                    temperature_c = excluded.temperature_c,
                    power_on_hours = excluded.power_on_hours
                """;

            command.Parameters.AddWithValue("$hour", sample.HourUtc);
            command.Parameters.AddWithValue("$drive", sample.DriveKey);
            command.Parameters.AddWithValue("$used", (object?)sample.PercentageUsed ?? DBNull.Value);
            command.Parameters.AddWithValue("$units", (object?)sample.DataUnitsWritten ?? DBNull.Value);
            command.Parameters.AddWithValue("$passed", sample.SmartPassed is bool passed ? (passed ? 1L : 0L) : DBNull.Value);
            command.Parameters.AddWithValue("$temp", (object?)sample.TemperatureC ?? DBNull.Value);
            command.Parameters.AddWithValue("$powerOn", (object?)sample.PowerOnHours ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
    }

    public void RecordIncident(IncidentRollup incident)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            // INSERT OR IGNORE: the engine's incident ids are deterministic
            // per rule+subject, so a recurring id after a restart keeps the
            // earliest episode rather than failing the insert.
            command.CommandText =
                """
                INSERT OR IGNORE INTO incidents (id, signature_id, opened_utc, payload)
                VALUES ($id, $signature, $opened, $payload)
                """;

            command.Parameters.AddWithValue("$id", incident.Id);
            command.Parameters.AddWithValue("$signature", (object?)incident.SignatureId ?? DBNull.Value);
            command.Parameters.AddWithValue("$opened", incident.OpenedUtc.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$payload", (object?)incident.PayloadJson ?? DBNull.Value);
            command.ExecuteNonQuery();
        }
    }

    public void DismissIncident(string incidentId, DateTimeOffset dismissedUtc)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText =
                "UPDATE incidents SET dismissed_utc = $dismissed WHERE id = $id AND dismissed_utc IS NULL";
            command.Parameters.AddWithValue("$dismissed", dismissedUtc.ToUnixTimeSeconds());
            command.Parameters.AddWithValue("$id", incidentId);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyDictionary<string, long> GetDriveDayTotals(long dayUtc)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT drive_key, write_bytes FROM drive_days WHERE day_utc = $day";
            command.Parameters.AddWithValue("$day", dayUtc);

            var totals = new Dictionary<string, long>(StringComparer.Ordinal);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                totals[reader.GetString(0)] = reader.GetInt64(1);
            }

            return totals;
        }
    }

    public long? GetSelfFootprintDay(long dayStartUtcEpochSeconds)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = "SELECT write_bytes FROM self_footprint_days WHERE day_start_utc = $day";
            command.Parameters.AddWithValue("$day", dayStartUtcEpochSeconds);

            var result = command.ExecuteScalar();
            return result is null or DBNull ? null : Convert.ToInt64(result);
        }
    }

    public void SetSelfFootprintDay(long dayStartUtcEpochSeconds, long writeBytes)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText =
                """
                INSERT INTO self_footprint_days (day_start_utc, write_bytes)
                VALUES ($day, $bytes)
                ON CONFLICT (day_start_utc) DO UPDATE SET write_bytes = excluded.write_bytes
                """;
            command.Parameters.AddWithValue("$day", dayStartUtcEpochSeconds);
            command.Parameters.AddWithValue("$bytes", writeBytes);
            command.ExecuteNonQuery();
        }
    }

    public void RunRetention(DateTimeOffset nowUtc)
    {
        lock (_gate)
        {
            long deleted = 0;

            deleted += Execute(
                "DELETE FROM process_minutes WHERE minute_utc < $cutoff",
                nowUtc.AddDays(-_config.ProcessMinuteRetentionDays).ToUnixTimeSeconds() / 60);

            deleted += Execute(
                "DELETE FROM drive_days WHERE day_utc < $cutoff",
                nowUtc.AddDays(-_config.DriveDayRetentionDays).ToUnixTimeSeconds() / 86400);

            deleted += Execute(
                "DELETE FROM smart_hourly WHERE hour_utc < $cutoff",
                nowUtc.AddDays(-_config.SmartHourlyRetentionDays).ToUnixTimeSeconds() / 3600);

            deleted += Execute(
                "DELETE FROM self_footprint_days WHERE day_start_utc < $cutoff",
                nowUtc.AddDays(-_config.SelfFootprintRetentionDays).ToUnixTimeSeconds());

            // Incidents are never deleted (spec: incidents persist until dismissed).

            if (deleted > 0)
            {
                // Reclaim freed pages in bounded chunks; a full VACUUM would
                // rewrite the whole database (heavy IO - against the
                // self-footprint goal) and is not needed while incremental
                // keeps up.
                using var command = _connection.CreateCommand();
                command.CommandText = "PRAGMA incremental_vacuum(256)";
                command.ExecuteNonQuery();
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            // Closing the last connection checkpoints and removes the WAL.
            _connection.Dispose();
        }

        GC.SuppressFinalize(this);
    }

    private void ApplyPragmas()
    {
        // WAL: readers (future timeline queries) never block the writer.
        ExecuteScalar("PRAGMA journal_mode=WAL");

        // WAL + NORMAL: fast commits; a power loss may lose the last
        // transactions but never corrupts the database (telemetry trade).
        Execute("PRAGMA synchronous=NORMAL");

        // Set at open: takes effect for a fresh database; an existing
        // database keeps its old setting until some VACUUM (we never force
        // one - incremental reclamation is enough).
        Execute("PRAGMA auto_vacuum=INCREMENTAL");
    }

    private void CreateSchema()
    {
        Execute(
            """
            CREATE TABLE IF NOT EXISTS process_minutes (
              minute_utc INTEGER NOT NULL,
              process_name TEXT NOT NULL,
              write_bytes INTEGER NOT NULL,
              PRIMARY KEY (minute_utc, process_name)
            ) WITHOUT ROWID
            """);

        Execute(
            """
            CREATE TABLE IF NOT EXISTS drive_days (
              day_utc INTEGER NOT NULL,
              drive_key TEXT NOT NULL,
              write_bytes INTEGER NOT NULL,
              PRIMARY KEY (day_utc, drive_key)
            ) WITHOUT ROWID
            """);

        Execute(
            """
            CREATE TABLE IF NOT EXISTS smart_hourly (
              hour_utc INTEGER NOT NULL,
              drive_key TEXT NOT NULL,
              percentage_used INTEGER,
              data_units_written INTEGER,
              smart_passed INTEGER,
              temperature_c INTEGER,
              power_on_hours INTEGER,
              PRIMARY KEY (hour_utc, drive_key)
            ) WITHOUT ROWID
            """);

        Execute(
            """
            CREATE TABLE IF NOT EXISTS incidents (
              id TEXT PRIMARY KEY,
              signature_id TEXT,
              opened_utc INTEGER NOT NULL,
              dismissed_utc INTEGER,
              payload TEXT
            )
            """);

        Execute(
            """
            CREATE TABLE IF NOT EXISTS self_footprint_days (
              day_start_utc INTEGER NOT NULL,
              write_bytes INTEGER NOT NULL,
              PRIMARY KEY (day_start_utc)
            ) WITHOUT ROWID
            """);

        // Migration hook: bump SchemaVersion and add ALTER/CREATE steps here
        // when the schema changes.
        long version = Convert.ToInt64(ExecuteScalar("PRAGMA user_version") ?? 0);
        if (version < SchemaVersion)
        {
            Execute($"PRAGMA user_version={SchemaVersion}");
        }
    }

    private SqliteCommand Prepare(SqliteTransaction transaction, string commandText)
    {
        var command = _connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = commandText;
        return command;
    }

    private int Execute(string commandText) => Execute(commandText, null);

    private int Execute(string commandText, long? parameter)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = commandText;
            if (parameter is long value)
            {
                command.Parameters.AddWithValue("$cutoff", value);
            }

            return command.ExecuteNonQuery();
        }
    }

    private object? ExecuteScalar(string commandText)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText = commandText;
            return command.ExecuteScalar();
        }
    }
}