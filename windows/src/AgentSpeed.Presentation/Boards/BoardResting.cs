using AgentSpeed.Core;

namespace AgentSpeed.Presentation.Boards;

/// <summary>
/// A board's resting rows (DESIGN 2c, <i>Resting rows</i>): while its agents <c>A</c> are none, the board is available and it
/// is not previewing an effect, up to 5 of the snapshot's resting agents of its available sources and its hosts, latest first.
/// Each is drawn as an idle group of its own; they never enter the ranking.
/// </summary>
public static class BoardResting
{
    public const int Rows = 5;

    /// <param name="reading">The board's reading of <paramref name="snapshot"/> (<see cref="OrbSubset.Reading(SpeedSnapshot, SourceSet?, IReadOnlySet{string}?)"/>).</param>
    public static IReadOnlyList<AgentStatus> Agents(SpeedSnapshot snapshot, SubsetReading reading, SourceSet? sources, IReadOnlySet<string>? hosts)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(reading);
        if (snapshot.RestingAgents.Count == 0 || reading.Agents.Count > 0 || reading.State != SubsetState.Available)
        {
            return [];
        }

        var included = sources ?? SourceSet.Everything;
        foreach (var source in reading.Unavailable)
        {
            included = included.Without(source);
        }

        foreach (var status in snapshot.Sources)
        {
            if (!status.Enabled)
            {
                included = included.Without(status.Kind);
            }
        }

        List<AgentStatus>? rows = null;
        foreach (var agent in snapshot.RestingAgents)
        {
            if (included.Contains(agent.Source) && (hosts is null || hosts.Contains(agent.Host)))
            {
                (rows ??= new List<AgentStatus>(Rows)).Add(agent);
                if (rows.Count == Rows)
                {
                    break;
                }
            }
        }

        return rows ?? [];
    }
}
