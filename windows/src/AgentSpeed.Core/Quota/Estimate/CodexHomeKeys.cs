using AgentSpeed.Core.Locations;

namespace AgentSpeed.Core.Quota.Estimate;

/// <summary>
/// Whose sign-in covers a rollout (QUOTAS 10.1 <i>Codex history</i>, <i>Keys</i> 2): in one of Orca's account homes that home's own, one
/// account for the home's whole life; elsewhere the default one, which names nobody while an account home shares its history. A file with
/// names in several homes is covered by none, since any of their accounts may have written it.
/// </summary>
public sealed class CodexHomeKeys
{
    private readonly IReadOnlyList<(string Folder, string? Key)> _homes;
    private readonly HashSet<string> _linked;

    /// <param name="homes">Folders with the account key of the rollouts below them, null when nobody can tell; the first that holds a file decides.</param>
    /// <param name="sharesHistory">The <c>sessions</c> folder of an account home is a link, so other rollouts may be any account's.</param>
    /// <param name="linked">The rollouts with several names, as they are read (METRICS 4.2 <i>Same file</i>); null for none.</param>
    public CodexHomeKeys(IReadOnlyList<(string Folder, string? Key)> homes, bool sharesHistory, IEnumerable<string>? linked = null)
    {
        ArgumentNullException.ThrowIfNull(homes);
        _homes = homes;
        _linked = new HashSet<string>(linked ?? [], LocationPaths.Comparer);
        SharesHistory = sharesHistory;
    }

    public static CodexHomeKeys None { get; } = new([], false);

    public bool SharesHistory { get; }

    internal CodexHomeKeys With(IEnumerable<string> linked) => new(_homes, SharesHistory, linked);

    /// <summary>The default sign-in says nothing about the file; <paramref name="key"/> is its account when its home names one.</summary>
    public bool TryGet(string file, out string? key)
    {
        if (_linked.Contains(file))
        {
            key = null;
            return true;
        }

        foreach (var (folder, known) in _homes)
        {
            if (LocationPaths.IsBelow(file, folder))
            {
                key = known;
                return true;
            }
        }

        key = null;
        return false;
    }

    internal bool SameAs(CodexHomeKeys other) => SharesHistory == other.SharesHistory && _homes.SequenceEqual(other._homes);
}
