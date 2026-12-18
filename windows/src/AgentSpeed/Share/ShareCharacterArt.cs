using System.Windows.Media.Imaging;
using AgentSpeed.Presentation.Colors;

namespace AgentSpeed.Share;

/// <summary>The character a card shows (SHARE 4), already composed, with its drop shadow.</summary>
/// <param name="Image">The still, cropped to the figure.</param>
/// <param name="Figure">The still at its export pixels (<see cref="Card.ShareFigureImage"/>).</param>
/// <param name="Shadow">The figure's soft shadow for the card's figure box (<see cref="Card.ShareFigureShadow"/>).</param>
/// <param name="Name">The caption under the figure: the character's name in the app language (no artist or license, SHARE 4).</param>
internal sealed record ShareCharacterArt(string Id, BitmapSource Image, BitmapSource Figure, BitmapSource? Shadow, Rgba Accent, string Name)
{
    public bool Equals(ShareCharacterArt? other) =>
        other is not null && Id == other.Id && ReferenceEquals(Image, other.Image) && Accent == other.Accent && Name == other.Name;

    public override int GetHashCode() => HashCode.Combine(Id, Name);
}
