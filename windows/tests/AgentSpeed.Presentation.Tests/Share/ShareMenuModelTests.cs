using AgentSpeed.Presentation.Localization;
using AgentSpeed.Presentation.Menus;
using AgentSpeed.Presentation.Settings;
using AgentSpeed.Presentation.Share;
using static AgentSpeed.Presentation.Tests.Share.ShareData;

namespace AgentSpeed.Presentation.Tests.Share;

public class ShareMenuModelTests
{
    [Theory]
    [InlineData(LanguageCodes.ZhHant)]
    [InlineData(LanguageCodes.En)]
    public void TheShareEntryOffersTheFiveKindsWithTheCareerLast(string language)
    {
        var loc = For(language);
        var entry = ShareMenuModel.Entry(loc);
        Assert.Equal(loc["share.menu"], entry.Label);
        Assert.Equal(new MenuIcon.Glyph(MenuGlyph.Share), entry.Icon);
        Assert.Null(entry.Action);
        var entries = entry.Submenu!.Entries;
        Assert.Equal(6, entries.Length);
        Assert.IsType<MenuSeparator>(entries[4]);
        var rows = entries.OfType<MenuRow>().ToArray();
        Assert.Equal(
            [loc["share.kind.day"], loc["share.kind.week"], loc["share.kind.month"], loc["share.kind.year"], loc["share.card.career"]],
            rows.Select(r => r.Label));
        Assert.Equal(ShareKinds.All.Select(k => (MenuAction)new MenuAction.OpenShare(k)), rows.Select(r => r.Action));
        Assert.Equal(
            [MenuGlyph.ShareDay, MenuGlyph.ShareWeek, MenuGlyph.ShareMonth, MenuGlyph.ShareYear, MenuGlyph.ShareCareer],
            rows.Select(r => Assert.IsType<MenuIcon.Glyph>(r.Icon).Kind));
    }

    [Fact]
    public void TheQuickMenuOffersSharingRightAfterTheDashboard()
    {
        var en = For(LanguageCodes.En);
        var rows = QuickMenuModel.Build(AppSettings.Default, SourceAvailability.All, en).Rows.Select(r => r.Label).ToList();
        Assert.Equal(rows.IndexOf(en["menu.dashboard"]) + 1, rows.IndexOf(en["share.menu"]));
        Assert.Equal(rows.IndexOf(en["share.menu"]) + 1, rows.IndexOf(en["history.open"]));
    }

    [Fact]
    public void TheDashboardMenuIsAHeaderOverTheFiveKinds()
    {
        var loc = For(LanguageCodes.En);
        var level = ShareMenuModel.Section(loc);
        var header = Assert.IsType<MenuRow>(level.Entries[0]);
        Assert.True(header.IsHeader);
        Assert.False(header.IsEnabled);
        Assert.Equal(loc["share.menu"], header.Label);
        Assert.Equal(new MenuIcon.Glyph(MenuGlyph.Share), header.Icon);
        var rows = level.Entries.Skip(1).OfType<MenuRow>().ToArray();
        Assert.Equal(ShareKinds.All.Select(k => (MenuAction)new MenuAction.OpenShare(k)), rows.Select(r => r.Action));
        Assert.IsType<MenuSeparator>(level.Entries[^2]);
        Assert.Equal(loc["share.card.career"], rows[^1].Label);
    }
}
