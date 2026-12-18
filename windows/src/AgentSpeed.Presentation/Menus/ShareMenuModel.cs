using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Share;
using static AgentSpeed.Presentation.Menus.MenuParts;

namespace AgentSpeed.Presentation.Menus;

/// <summary>
/// The share entry every menu offers (SHARE 7): <c>share.menu</c> ▸ the five card kinds, each opening the share window on
/// it, the career (<c>share.card.career</c>) after a separator.
/// </summary>
public static class ShareMenuModel
{
    public static MenuRow Entry(Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var rows = new List<MenuEntry>(ShareKinds.All.Count + 1);
        foreach (var kind in ShareKinds.All)
        {
            if (kind == ShareKind.Career)
            {
                rows.Add(MenuSeparator.Instance);
            }

            rows.Add(Command(localizer[TitleKey(kind)], new MenuAction.OpenShare(kind), Glyph(kind)));
        }

        return Submenu(localizer["share.menu"], rows) with { Icon = new MenuIcon.Glyph(MenuGlyph.Share) };
    }

    /// <summary>
    /// The dashboard's right-click menu (SHARE 7): a <c>share.menu</c> header with the share symbol over the five kinds.
    /// </summary>
    public static MenuLevel Section(Localizer localizer)
    {
        ArgumentNullException.ThrowIfNull(localizer);
        var rows = new List<MenuEntry>
        {
            new MenuRow(localizer["share.menu"]) { Icon = new MenuIcon.Glyph(MenuGlyph.Share), IsHeader = true, IsEnabled = false },
        };
        foreach (var kind in ShareKinds.All)
        {
            if (kind == ShareKind.Career)
            {
                rows.Add(MenuSeparator.Instance);
            }

            rows.Add(Command(localizer[TitleKey(kind)], new MenuAction.OpenShare(kind), Glyph(kind)));
        }

        return new MenuLevel([.. rows]);
    }

    /// <summary><c>share.kind.week</c>; the career reads <c>share.card.career</c>.</summary>
    public static string TitleKey(ShareKind kind) => kind == ShareKind.Career ? "share.card.career" : ShareKinds.TitleKey(kind);

    public static MenuGlyph Glyph(ShareKind kind) => kind switch
    {
        ShareKind.Day => MenuGlyph.ShareDay,
        ShareKind.Month => MenuGlyph.ShareMonth,
        ShareKind.Year => MenuGlyph.ShareYear,
        ShareKind.Career => MenuGlyph.ShareCareer,
        _ => MenuGlyph.ShareWeek,
    };
}
