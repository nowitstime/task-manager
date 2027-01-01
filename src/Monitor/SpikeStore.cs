using Microsoft.Data.Sqlite;
using TaskManager.Core;

namespace TaskManager.Monitor;

/// <summary>Remembers spikes, and what each app normally uses, for 30 days in a small database on this PC.</summary>
internal sealed class SpikeStore : IDisposable
{
    private readonly SqliteConnection _db;

    public SpikeStore(string folder)
    {
        Directory.CreateDirectory(folder);
        SQLitePCL.Batteries_V2.Init();
        _db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Path.Combine(folder, "history.db"), Pooling = false }.ToString());
        _db.Open();
        Run("CREATE TABLE IF NOT EXISTS spikes (start INTEGER, metric INTEGER, app TEXT, app_group INTEGER, peak REAL, PRIMARY KEY (start, metric))");
        // Added later, for spikes on drives.
        if (Number("SELECT COUNT(*) FROM pragma_table_info('spikes') WHERE name = 'drive'") == 0)
        {
            Run("ALTER TABLE spikes ADD COLUMN drive TEXT");
            Run("ALTER TABLE spikes ADD COLUMN guess INTEGER NOT NULL DEFAULT 0");
        }
        if (Number("SELECT COUNT(*) FROM pragma_table_info('spikes') WHERE name = 'ended'") == 0) Run("ALTER TABLE spikes ADD COLUMN ended INTEGER");
        // For an app that got in the way of a full-screen one.
        if (Number("SELECT COUNT(*) FROM pragma_table_info('spikes') WHERE name = 'full_screen'") == 0)
        {
            Run("ALTER TABLE spikes ADD COLUMN full_screen TEXT");
            Run("ALTER TABLE spikes ADD COLUMN full_screen_use REAL");
        }
        if (Number("SELECT COUNT(*) FROM pragma_table_info('spikes') WHERE name = 'path'") == 0) Run("ALTER TABLE spikes ADD COLUMN path TEXT");
        // When the monitor was running. Spikes that were going on when it last ended without warning ended then, as far as is known.
        Run("CREATE TABLE IF NOT EXISTS running (start INTEGER PRIMARY KEY, ended INTEGER)");
        Run("UPDATE spikes SET ended = MAX(start, (SELECT MAX(ended) FROM running)) WHERE ended IS NULL AND start >= (SELECT MAX(start) FROM running)");
        Run("DELETE FROM running WHERE ended < $before", ("$before", DateTime.UtcNow.AddDays(-30).Ticks));
        Run("CREATE TABLE IF NOT EXISTS habits (day INTEGER, app TEXT, metric INTEGER, minutes BLOB, PRIMARY KEY (day, app, metric))");
        Run("DELETE FROM habits WHERE day < $before", ("$before", DateOnly.FromDateTime(DateTime.Today).DayNumber - Habits.KeepDays));
        Run("DELETE FROM spikes WHERE start < $before", ("$before", DateTime.UtcNow.AddDays(-30).Ticks));
    }

    public void Save(Spike s) => Run(
        "INSERT INTO spikes (start, metric, app, app_group, peak, drive, guess, ended, full_screen, full_screen_use, path) VALUES ($start, $metric, $app, $group, $peak, $drive, $guess, $ended, $full, $fullUse, $path) ON CONFLICT DO UPDATE SET peak = $peak, ended = $ended",
        ("$start", s.Start.ToUniversalTime().Ticks), ("$metric", (int)s.Metric), ("$app", s.App), ("$group", (int)s.Group), ("$peak", s.Peak),
        ("$drive", (object?)s.Drive ?? DBNull.Value), ("$guess", s.Guess ? 1 : 0), ("$ended", (object?)s.End?.ToUniversalTime().Ticks ?? DBNull.Value),
        ("$full", (object?)s.FullScreen ?? DBNull.Value), ("$fullUse", (object?)s.FullScreenUse ?? DBNull.Value), ("$path", (object?)s.Path ?? DBNull.Value));

    // Some early CPU and GPU spikes stay saved but aren't shown: those without an end are from before games and video
    // were left out, and those under 80% without a full-screen app also counted games that were still starting.
    public List<Spike> Since(DateTime time)
    {
        using var command = _db.CreateCommand();
        command.CommandText = "SELECT start, metric, app, app_group, peak, drive, guess, ended, full_screen, full_screen_use, path FROM spikes WHERE NOT (metric <= 1 AND (peak < 80 OR ended IS NULL) AND full_screen IS NULL) AND MAX(start, IFNULL(ended, 0)) >= $since ORDER BY start DESC LIMIT 2000";
        command.Parameters.AddWithValue("$since", time.ToUniversalTime().Ticks);
        using var row = command.ExecuteReader();
        var result = new List<Spike>();
        while (row.Read())
            result.Add(new Spike(new DateTime(row.GetInt64(0), DateTimeKind.Utc).ToLocalTime(), (Metric)row.GetInt32(1),
                row.GetString(2), (AppGroup)row.GetInt32(3), row.GetDouble(4), false)
            { Drive = row.IsDBNull(5) ? null : row.GetString(5), Guess = row.GetInt32(6) != 0,
              End = row.IsDBNull(7) ? null : new DateTime(row.GetInt64(7), DateTimeKind.Utc).ToLocalTime(),
              FullScreen = row.IsDBNull(8) ? null : row.GetString(8), FullScreenUse = row.IsDBNull(9) ? null : row.GetDouble(9), Path = row.IsDBNull(10) ? null : row.GetString(10) });
        return result;
    }

    public void Save(Session s) => Run("INSERT INTO running VALUES ($start, $ended) ON CONFLICT DO UPDATE SET ended = $ended",
        ("$start", s.Start.ToUniversalTime().Ticks), ("$ended", s.End.ToUniversalTime().Ticks));

    /// <summary>When the monitor was running, oldest first.</summary>
    public List<Session> Sessions(DateTime since)
    {
        using var command = _db.CreateCommand();
        command.CommandText = "SELECT start, ended FROM running WHERE ended >= $since ORDER BY start";
        command.Parameters.AddWithValue("$since", since.ToUniversalTime().Ticks);
        using var row = command.ExecuteReader();
        var result = new List<Session>();
        while (row.Read())
            result.Add(new Session(new DateTime(row.GetInt64(0), DateTimeKind.Utc).ToLocalTime(), new DateTime(row.GetInt64(1), DateTimeKind.Utc).ToLocalTime()));
        return result;
    }

    public List<HabitRow> LoadHabits()
    {
        using var command = _db.CreateCommand();
        command.CommandText = "SELECT day, app, metric, minutes FROM habits";
        using var row = command.ExecuteReader();
        var result = new List<HabitRow>();
        while (row.Read())
        {
            var bytes = (byte[])row[3];
            var minutes = new ushort[bytes.Length / 2];
            Buffer.BlockCopy(bytes, 0, minutes, 0, minutes.Length * 2);
            result.Add(new HabitRow(row.GetInt32(0), row.GetString(1), (Metric)row.GetInt32(2), minutes));
        }
        return result;
    }

    public void Save(List<HabitRow> rows)
    {
        if (rows.Count == 0) return;
        Run("BEGIN");
        try
        {
            foreach (var r in rows)
            {
                var bytes = new byte[r.Minutes.Length * 2];
                Buffer.BlockCopy(r.Minutes, 0, bytes, 0, bytes.Length);
                Run("INSERT INTO habits VALUES ($day, $app, $metric, $minutes) ON CONFLICT DO UPDATE SET minutes = $minutes",
                    ("$day", r.Day), ("$app", r.App), ("$metric", (int)r.Metric), ("$minutes", bytes));
            }
            Run("COMMIT");
        }
        catch { Run("ROLLBACK"); throw; }
    }

    private long Number(string sql)
    {
        using var command = _db.CreateCommand();
        command.CommandText = sql;
        return (long)command.ExecuteScalar()!;
    }

    private void Run(string sql, params (string Name, object Value)[] values)
    {
        using var command = _db.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        command.ExecuteNonQuery();
    }

    public void Dispose() => _db.Dispose();
}
