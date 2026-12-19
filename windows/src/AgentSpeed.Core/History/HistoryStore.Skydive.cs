namespace AgentSpeed.Core.History;

internal sealed partial class HistoryStore
{
    /// <summary>
    /// The source prunes its event log. Upsert high-water marks instead of adding every rescan,
    /// so a partially expired day or a temporarily locked account cannot erase the earlier totals.
    /// </summary>
    internal IReadOnlyList<SkydiveDay> MergeSkydive(IReadOnlyList<SkydiveDay> days)
    {
        _connection.Execute("""
            CREATE TABLE IF NOT EXISTS skydive_days (
                day INTEGER PRIMARY KEY, commands INTEGER NOT NULL, results INTEGER NOT NULL,
                reasoning INTEGER NOT NULL, active_seconds INTEGER NOT NULL, peak_commands INTEGER NOT NULL)
            """);
        using var insert = _connection.Prepare("""
            INSERT INTO skydive_days(day,commands,results,reasoning,active_seconds,peak_commands) VALUES(?,?,?,?,?,?)
            ON CONFLICT(day) DO UPDATE SET
                commands = max(commands, excluded.commands), results = max(results, excluded.results),
                reasoning = max(reasoning, excluded.reasoning), active_seconds = max(active_seconds, excluded.active_seconds),
                peak_commands = max(peak_commands, excluded.peak_commands)
            """);
        _connection.Transaction(() =>
        {
            foreach (var day in days)
            {
                insert.Bind(1, day.Day.DayNumber).Bind(2, day.Commands).Bind(3, day.Results)
                    .Bind(4, day.Reasoning).Bind(5, day.ActiveSeconds).Bind(6, day.PeakCommands).Run();
            }
        });

        var retained = days.ToDictionary(d => d.Day);
        var result = new List<SkydiveDay>();
        using var read = _connection.Prepare("SELECT day,commands,results,reasoning,active_seconds,peak_commands FROM skydive_days ORDER BY day");
        while (read.Step())
        {
            var saved = new SkydiveDay(DateOnly.FromDayNumber((int)read.GetInt64(0)), read.GetInt64(1),
                read.GetInt64(2), read.GetInt64(3), read.GetInt64(4), read.GetInt64(5));
            // Do not display a partial time breakdown beside a full day after source expiry.
            result.Add(retained.TryGetValue(saved.Day, out var fresh) && fresh with { Hours = null, MinuteActivity = null } == saved ? fresh : saved);
        }

        return result;
    }
}
