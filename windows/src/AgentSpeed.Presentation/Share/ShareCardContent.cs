using AgentSpeed.Presentation.Colors;

namespace AgentSpeed.Presentation.Share;

/// <summary>An honorary title and the motto that goes with it (SHARE 3).</summary>
public sealed record ShareTitle(string Title, string Motto);

/// <summary>A big figure in the reader's units (SHARE 5): <c>6.82</c> + <c>億</c>; the unit is empty below the first step.</summary>
public readonly record struct ShareCompact(string Number, string Unit);

/// <summary>Everything a card prints, in words (SHARE 5); drawn by the app's card renderer.</summary>
public sealed record ShareCardContent
{
    public sealed record ChampionBlock(string Eyebrow, string Name, Rgba Tint, ShareTitle? Title);

    /// <param name="Fraction">Share of the card's whole, 0…1, for the bar.</param>
    /// <param name="Detail">The amount, or null when amounts are hidden or zero.</param>
    public sealed record Row(string Name, Rgba Tint, string Value, string? Detail, double Fraction);

    public sealed record Stat(string Label, string Value);

    public required string Kind { get; init; }

    public required string Range { get; init; }

    public required bool IsEmpty { get; init; }

    public required string EmptyText { get; init; }

    public required string HeroEyebrow { get; init; }

    public required ShareCompact Hero { get; init; }

    public required string Exact { get; init; }

    public string? Cost { get; init; }

    public ChampionBlock? Champion { get; init; }

    public required string RowsTitle { get; init; }

    /// <summary>The rows at four, three and two lines (SHARE 5): the card keeps the most that fit beside a long title.</summary>
    public required IReadOnlyList<IReadOnlyList<Row>> RowSets { get; init; }

    public IReadOnlyList<Row> Rows => RowSets.Count > 0 ? RowSets[0] : [];

    public required IReadOnlyList<Stat> Stats { get; init; }

    public required string Footer { get; init; }

    public required string Address { get; init; }

    /// <summary>The glow when no character is shown: the champion's color.</summary>
    public required Rgba Tint { get; init; }

    public bool Equals(ShareCardContent? other) =>
        other is not null && Kind == other.Kind && Range == other.Range && IsEmpty == other.IsEmpty && EmptyText == other.EmptyText
        && HeroEyebrow == other.HeroEyebrow && Hero == other.Hero && Exact == other.Exact && Cost == other.Cost
        && Equals(Champion, other.Champion) && RowsTitle == other.RowsTitle && RowSets.Count == other.RowSets.Count
        && RowSets.Zip(other.RowSets).All(p => p.First.SequenceEqual(p.Second))
        && Stats.SequenceEqual(other.Stats) && Footer == other.Footer && Address == other.Address && Tint == other.Tint;

    public override int GetHashCode() => HashCode.Combine(Kind, Range, Hero, Exact, Cost, Champion, Rows.Count, Stats.Count);
}
