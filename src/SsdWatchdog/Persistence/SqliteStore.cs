using System.Diagnostics;
using System.IO;
using Microsoft.Data.Sqlite;
using SsdWatchdog.Detection;

namespace SsdWatchdog.Persistence;

/// <summary>
/// The app's SQLite store (ticket #6): one database under
/// %LOCALAPPDATA%\SSD Watchdog (per-user, non-roaming, no admin - a growing
/// multi-MB database must never roam) holding the append-only rollups with
/// the spec's retention windows, the Self-footprint daily totals, and the
/// incidents table.
///
/// Two seams, one connection:
///   - <see cref="IRollupStore"/>: the recorder's rollup boundary (this
///     ticket);
///   - <see cref="IIncidentStore"/>: ticket #7's incident lifecycle - the
///     engine is the SINGLE incident writer through this interface. The
///     incidents table is the one legitimately non-append-only table (it
///     UPDATEs last-seen/dismissal marks); the rollup tables stay
///     INSERT-only, retention deletes being the sole other writes.
///
/// One long-lived connection for both, every operation under a lock: ADO.NET
/// connections are not for concurrent multi-threaded use, and splitting the
/// seams over two connections would only add writer-vs-writer locking for no
/// gain (the monitor loop's background thread drives both).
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
///   - Batched commits: the recorder's flush cycle lands as ONE transaction
///     (per-transaction overhead dominates SQLite insert cost).
///
/// Thin adapter: NO dedicated unit-test surface in v1 (spec: Testing
/// Decisions - engine-seam-only); the engine tests fake the interfaces, and
/// this adapter is verified by the documented manual run (record, terminate,
/// relaunch, rows accumulate) instead.
/// </summary>
public sealed class SqliteStore : IRollupStore, IIncidentStore, IDisposable
{
    /// <summary>
    /// The rollup schema's migration counter (PRAGMA user_version).
    /// 2: ticket #23 added file_minutes (Deep-scan file-level rollups) -
    /// CREATE TABLE IF NOT EXISTS covers fresh and existing databases; the
    /// bump records the schema change for future migrations.
    /// </summary>
    private const int SchemaVersion = 2;

    private readonly PersistenceConfig _config;
    private readonly SqliteConnection _connection;
    private readonly object _gate = new();

    public SqliteStore(string databasePath, PersistenceConfig config)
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
            EnsureIncidentsSchema();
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
    /// follow the user across machines), and the same folder as the config
    /// file (ticket #7). The SSD_WATCHDOG_DATA_DIR override redirects it for
    /// verification runs (ticket #24's scratch isolation).
    /// </summary>
    public static string GetDefaultDatabasePath() =>
        Path.Combine(
            AppDataDirectory.Get(),
            "ssd-watchdog.db");

    // ---------- IRollupStore: rollups ----------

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

    public void CommitFileRollups(IReadOnlyList<FileMinuteRollup> fileRows)
    {
        lock (_gate)
        {
            if (fileRows.Count == 0)
            {
                return;
            }

            using var transaction = _connection.BeginTransaction();
            using var command = Prepare(
                transaction,
                """
                INSERT INTO file_minutes (minute_utc, process_name, file_path, write_bytes)
                VALUES ($minute, $process, $path, $bytes)
                """);

            var minute = command.Parameters.Add("$minute", SqliteType.Integer);
            var process = command.Parameters.Add("$process", SqliteType.Text);
            var path = command.Parameters.Add("$path", SqliteType.Text);
            var bytes = command.Parameters.Add("$bytes", SqliteType.Integer);

            foreach (var row in fileRows)
            {
                minute.Value = row.MinuteUtc;
                process.Value = row.ProcessName;
                path.Value = row.FilePath;
                bytes.Value = row.WriteBytes;
                command.ExecuteNonQuery();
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

    public IReadOnlyList<ProcessMinuteRollup> GetProcessMinutes(long sinceMinuteUtc)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText =
                "SELECT minute_utc, process_name, write_bytes FROM process_minutes " +
                "WHERE minute_utc >= $since ORDER BY minute_utc";
            command.Parameters.AddWithValue("$since", sinceMinuteUtc);

            var rows = new List<ProcessMinuteRollup>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new ProcessMinuteRollup(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2)));
            }

            return rows;
        }
    }

    public IReadOnlyList<FileMinuteRollup> GetFileMinutes(long sinceMinuteUtc)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText =
                "SELECT minute_utc, process_name, file_path, write_bytes FROM file_minutes " +
                "WHERE minute_utc >= $since ORDER BY minute_utc, process_name, file_path";
            command.Parameters.AddWithValue("$since", sinceMinuteUtc);

            var rows = new List<FileMinuteRollup>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new FileMinuteRollup(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetInt64(3)));
            }

            return rows;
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

    /// <summary>
    /// The stored per-drive/day totals for the last <paramref name="days"/> UTC
    /// days INCLUDING today (ticket #8: the Advanced view's TB/day trend and
    /// sparkline). Oldest day first; days without rows are simply absent - the
    /// view shows an honest gap, never a fabricated zero. Read-only query on
    /// the concrete store (the IRollupStore boundary stays as the recorder
    /// left it).
    /// </summary>
    public IReadOnlyList<DriveDayRollup> GetDriveDayHistory(int days)
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText =
                """
                SELECT day_utc, drive_key, write_bytes
                FROM drive_days
                WHERE day_utc >= $cutoff
                ORDER BY day_utc, drive_key
                """;
            long todayUtc = (DateTimeOffset.UtcNow.UtcDateTime.Date - DateTime.UnixEpoch).Days;
            command.Parameters.AddWithValue("$cutoff", todayUtc - Math.Max(days, 1) + 1);

            var rows = new List<DriveDayRollup>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new DriveDayRollup(reader.GetInt64(0), reader.GetString(1), reader.GetInt64(2)));
            }

            return rows;
        }
    }

    /// <summary>
    /// Every stored Self-footprint daily total, oldest day first (ticket #8:
    /// the Advanced view's cumulative "Y GB / N days" figure). Read-only
    /// query on the concrete store.
    /// </summary>
    public IReadOnlyList<SelfFootprintDay> GetSelfFootprintHistory()
    {
        lock (_gate)
        {
            using var command = _connection.CreateCommand();
            command.CommandText =
                """
                SELECT day_start_utc, write_bytes
                FROM self_footprint_days
                ORDER BY day_start_utc
                """;

            var rows = new List<SelfFootprintDay>();
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                rows.Add(new SelfFootprintDay(reader.GetInt64(0), reader.GetInt64(1)));
            }

            return rows;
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
                "DELETE FROM file_minutes WHERE minute_utc < $cutoff",
                nowUtc.AddDays(-_config.FileMinuteRetentionDays).ToUnixTimeSeconds() / 60);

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

    // ---------- IIncidentStore: incident lifecycle (ticket #7) ----------
    //
    // Contract: these methods MUST NOT throw - the engine assumes it. Every
    // failure degrades internally (a debug log; LoadEpisodes returns an empty
    // history) so a broken store never takes the watchdog down.

    public IReadOnlyList<IncidentEpisode> LoadEpisodes()
    {
        lock (_gate)
        {
            try
            {
                using var command = _connection.CreateCommand();
                command.CommandText =
                    """
                    SELECT id, opened_utc, kind, subject, drive_key, process_name, signature_id,
                           notified_utc, last_seen_utc, dismissed_utc
                    FROM incidents
                    """;

                var episodes = new List<IncidentEpisode>();
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var kindText = reader.GetString(2);
                    if (!Enum.TryParse<IncidentKind>(kindText, out var kind))
                    {
                        // Corrupt/unrecognised kind text: skip the row rather
                        // than guess (history degrades, the app does not).
                        Debug.WriteLine($"[ssd-watchdog] incident row skipped (unknown kind '{kindText}').");
                        continue;
                    }

                    episodes.Add(new IncidentEpisode(
                        reader.GetString(0),
                        kind,
                        reader.GetString(3),
                        NullableString(reader, 4),
                        reader.GetString(5), // process_name: NOT NULL by schema (the engine always names a writer)
                        NullableString(reader, 6),
                        DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(1)),
                        NullableInstant(reader, 7),
                        NullableInstant(reader, 8),
                        NullableInstant(reader, 9)));
                }

                return episodes;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ssd-watchdog] incident load failure (history degraded): {ex.Message}");
                return [];
            }
        }
    }

    public void RecordOpened(IncidentEpisode episode)
    {
        lock (_gate)
        {
            try
            {
                // One statement = the notified marker is persisted WITH the
                // row (mark-then-notify: a crash between commit and toast
                // display loses the toast, never duplicates it).
                using var command = _connection.CreateCommand();
                command.CommandText =
                    """
                    INSERT OR REPLACE INTO incidents
                        (id, opened_utc, kind, subject, drive_key, process_name, signature_id,
                         notified_utc, last_seen_utc, dismissed_utc)
                    VALUES ($id, $opened, $kind, $subject, $drive, $process, $signature,
                            $notified, $lastSeen, $dismissed)
                    """;

                command.Parameters.AddWithValue("$id", episode.IncidentId);
                command.Parameters.AddWithValue("$opened", episode.OpenedUtc.ToUnixTimeSeconds());
                command.Parameters.AddWithValue("$kind", episode.Kind.ToString());
                command.Parameters.AddWithValue("$subject", episode.Subject);
                command.Parameters.AddWithValue("$drive", (object?)episode.Drive ?? DBNull.Value);
                command.Parameters.AddWithValue("$process", episode.TopWriterProcess);
                command.Parameters.AddWithValue("$signature", (object?)episode.SignatureId ?? DBNull.Value);
                command.Parameters.AddWithValue("$notified", NullableSeconds(episode.NotifiedUtc));
                command.Parameters.AddWithValue("$lastSeen", NullableSeconds(episode.LastSeenUtc));
                command.Parameters.AddWithValue("$dismissed", NullableSeconds(episode.DismissedUtc));
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ssd-watchdog] incident open not persisted: {ex.Message}");
            }
        }
    }

    public void TouchLastSeen(string incidentId, DateTimeOffset at)
    {
        lock (_gate)
        {
            try
            {
                // COLLATE NOCASE on the column mirrors the in-memory store's
                // ordinal-ignore-case id matching.
                using var command = _connection.CreateCommand();
                command.CommandText =
                    "UPDATE incidents SET last_seen_utc = $at WHERE id COLLATE NOCASE = $id AND dismissed_utc IS NULL";
                command.Parameters.AddWithValue("$at", at.ToUnixTimeSeconds());
                command.Parameters.AddWithValue("$id", incidentId);
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ssd-watchdog] incident last-seen not updated: {ex.Message}");
            }
        }
    }

    public void MarkDismissed(string incidentId, DateTimeOffset at)
    {
        lock (_gate)
        {
            try
            {
                using var command = _connection.CreateCommand();
                command.CommandText =
                    "UPDATE incidents SET dismissed_utc = $at WHERE id COLLATE NOCASE = $id AND dismissed_utc IS NULL";
                command.Parameters.AddWithValue("$at", at.ToUnixTimeSeconds());
                command.Parameters.AddWithValue("$id", incidentId);
                command.ExecuteNonQuery();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[ssd-watchdog] incident dismissal not persisted: {ex.Message}");
            }
        }
    }

    // ---------- lifecycle ----------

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
        // WAL: readers (the timeline, history queries) never block the writer.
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
            CREATE TABLE IF NOT EXISTS file_minutes (
              minute_utc INTEGER NOT NULL,
              process_name TEXT NOT NULL,
              file_path TEXT NOT NULL,
              write_bytes INTEGER NOT NULL,
              PRIMARY KEY (minute_utc, process_name, file_path)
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
            CREATE TABLE IF NOT EXISTS self_footprint_days (
              day_start_utc INTEGER NOT NULL,
              write_bytes INTEGER NOT NULL,
              PRIMARY KEY (day_start_utc)
            ) WITHOUT ROWID
            """);

        // Migration hook: bump SchemaVersion and add ALTER/CREATE steps here
        // when the rollup schema changes.
        long version = Convert.ToInt64(ExecuteScalar("PRAGMA user_version") ?? 0);
        if (version < SchemaVersion)
        {
            Execute($"PRAGMA user_version={SchemaVersion}");
        }
    }

    /// <summary>
    /// The incidents table: episode identity (id, opened_utc) - every episode
    /// of a deterministic incident key is its own row, so the timeline keeps
    /// full history after dismissal - plus the lifecycle columns ticket #7's
    /// IIncidentStore needs. A pre-release dev database carrying an older
    /// shape - ticket #6's first sketch (id-only primary key, JSON payload
    /// column) or the pre-rename "rule" column - is dropped and recreated
    /// (detected by the missing "kind" column): pre-release, and nothing
    /// user-visible ever landed in it yet. The rollup tables are untouched.
    /// </summary>
    private void EnsureIncidentsSchema()
    {
        // Drop + recreate any pre-release shape: anything without the current
        // "kind" column (the oldest first-sketch shape, or the pre-rename
        // "rule" column). The dev machine's verification-run incident rows go
        // with it - accepted pre-release loss, documented in the work log.
        if (TableExists("incidents") && !HasColumn("incidents", "kind"))
        {
            Debug.WriteLine("[ssd-watchdog] migrating the pre-release incidents table shape (drop + recreate).");
            Execute("DROP TABLE incidents");
        }

        Execute(
            """
            CREATE TABLE IF NOT EXISTS incidents (
              id TEXT NOT NULL,
              opened_utc INTEGER NOT NULL,
              kind TEXT NOT NULL,
              subject TEXT NOT NULL,
              drive_key TEXT,
              process_name TEXT NOT NULL,
              signature_id TEXT,
              notified_utc INTEGER,
              last_seen_utc INTEGER,
              dismissed_utc INTEGER,
              PRIMARY KEY (id, opened_utc)
            ) WITHOUT ROWID
            """);
    }

    private bool TableExists(string tableName)
    {
        // Table names here are internal constants - no interpolation risk.
        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = '{tableName}'";
        return command.ExecuteScalar() is not null;
    }

    private bool HasColumn(string tableName, string columnName)
    {
        using var command = _connection.CreateCommand();
        command.CommandText = $"SELECT 1 FROM pragma_table_info('{tableName}') WHERE name = '{columnName}'";
        return command.ExecuteScalar() is not null;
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

    private static string? NullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static DateTimeOffset? NullableInstant(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : DateTimeOffset.FromUnixTimeSeconds(reader.GetInt64(ordinal));

    private static object NullableSeconds(DateTimeOffset? value) =>
        value is { } instant ? instant.ToUnixTimeSeconds() : DBNull.Value;
}