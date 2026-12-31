#include <gtest/gtest.h>

#include "desktop_accessibility.hpp"

// DESIGN 7: what the settings portal's answer means for motion and contrast, with the standard keys and with those of
// GNOME and KDE that it passes on.
namespace {

const QString kAppearance = QStringLiteral("org.freedesktop.appearance");
const QString kGnome = QStringLiteral("org.gnome.desktop.interface");
const QString kGnomeAccessibility = QStringLiteral("org.gnome.desktop.a11y.interface");
const QString kKde = QStringLiteral("org.kde.kdeglobals.KDE");

DesktopAccessibility::Settings setting(const QString& space, const char* key, const QVariant& value) {
    return {{space, QVariantMap{{QLatin1String(key), value}}}};
}

bool reduced(const DesktopAccessibility::Settings& settings) { return DesktopAccessibility::wishes(settings).reducedMotion; }
bool contrast(const DesktopAccessibility::Settings& settings) { return DesktopAccessibility::wishes(settings).highContrast; }

TEST(DesktopAccessibility, WithoutAnAnswerNothingIsAskedFor) {
    EXPECT_EQ(DesktopAccessibility::wishes({}), DesktopAccessibility::Wishes{});
    EXPECT_FALSE(reduced({}) || contrast({}));
}

TEST(DesktopAccessibility, TheStandardKeysAskWithOne) {
    EXPECT_TRUE(reduced(setting(kAppearance, "reduced-motion", 1U)));
    EXPECT_TRUE(contrast(setting(kAppearance, "contrast", 1U)));
    EXPECT_FALSE(contrast(setting(kAppearance, "reduced-motion", 1U))) << "each on its own";
    // Unknown numbers are no preference, and so is anything that is not a number.
    for (const QVariant& other : {QVariant(0U), QVariant(2U), QVariant(QStringLiteral("on")), QVariant()}) {
        EXPECT_FALSE(reduced(setting(kAppearance, "reduced-motion", other)));
        EXPECT_FALSE(contrast(setting(kAppearance, "contrast", other)));
    }
}

TEST(DesktopAccessibility, GnomeAndKdeSayItInTheirOwnWay) {
    EXPECT_TRUE(reduced(setting(kGnome, "enable-animations", false)));
    EXPECT_FALSE(reduced(setting(kGnome, "enable-animations", true)));
    EXPECT_TRUE(contrast(setting(kGnomeAccessibility, "high-contrast", true)));
    EXPECT_FALSE(contrast(setting(kGnomeAccessibility, "high-contrast", false)));
    EXPECT_TRUE(reduced(setting(kKde, "AnimationDurationFactor", QStringLiteral("0"))));
    for (const char* factor : {"1", "0.5", "", "fast"}) EXPECT_FALSE(reduced(setting(kKde, "AnimationDurationFactor", QLatin1String(factor)))) << factor;
}

TEST(DesktopAccessibility, TheStandardKeyForMotionWinsOverADesktopsOwn) {
    auto settings = setting(kGnome, "enable-animations", false);
    settings.insert(kAppearance, {{QStringLiteral("reduced-motion"), 0U}});
    EXPECT_FALSE(reduced(settings));
    settings.insert(kAppearance, {{QStringLiteral("color-scheme"), 1U}});
    EXPECT_TRUE(reduced(settings)) << "a portal without the key";
}

}  // namespace
