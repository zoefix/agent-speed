#include <gtest/gtest.h>

#include <QDir>
#include <QFile>
#include <QJsonDocument>
#include <QJsonObject>
#include <QSettings>

#include "agentspeed/location_entries.hpp"
#include "preferences.hpp"
#include "source_colors.hpp"
#include "source_locations_view.hpp"

// Alma in the app (DESIGN 1, 4b, 5): its colour, CSV id, settings group, location list and strings.
// The Qt application, its settings and the home folder come from source_location_settings_test.cpp's environment.
using namespace agentspeed;

namespace {

class AlmaSettings : public ::testing::Test {
protected:
    void SetUp() override { QSettings().clear(); }
    void TearDown() override { QSettings().clear(); }
    static QString readText(const QString& path) {
        QFile file(path);
        EXPECT_TRUE(file.open(QIODevice::ReadOnly)) << path.toStdString();
        return QString::fromUtf8(file.readAll());
    }
};

}  // namespace

TEST_F(AlmaSettings, TheSourceSitsAfterMiniMaxCodeWithItsOwnListAndCaption) {
    {
        QSettings settings;
        settings.setValue(QStringLiteral("sources/disabled"), QStringList{QStringLiteral("hermes")});
    }
    Preferences prefs;
    EXPECT_TRUE(prefs.sourceEnabled(QStringLiteral("alma"))) << "on for settings saved before it";
    EXPECT_EQ(prefs.sourceLocations()[RootFamily::Alma], LocationList{DataLocation::automaticEntry()});
    EXPECT_TRUE(prefs.monitorConfig().enabled.contains(SourceKind::Alma));
    prefs.setSourceEnabled(QStringLiteral("alma"), false);
    const auto stored = Preferences().monitorConfig().enabled;
    EXPECT_FALSE(stored.contains(SourceKind::Alma)) << "persisted";
    EXPECT_TRUE(stored.contains(SourceKind::MiniMaxCode)) << "its own switch";

    SourceLocationsView view(prefs);
    const auto groups = view.groups();
    ASSERT_GE(groups.size(), 1);
    const auto group = groups.back().toMap();
    EXPECT_EQ(group.value(QStringLiteral("list")).toString(), QStringLiteral("alma"));
    EXPECT_EQ(group.value(QStringLiteral("sources")).toStringList(), QStringList{QStringLiteral("alma")});
    EXPECT_EQ(group.value(QStringLiteral("hint")).toString(), QStringLiteral("settings.sources.almaHint"));
    EXPECT_FALSE(group.value(QStringLiteral("acceptsFile")).toBool());
}

TEST_F(AlmaSettings, ColorCsvIdAndStrings) {
    EXPECT_EQ(sourceColor(QStringLiteral("alma")).name().toUpper(), QStringLiteral("#009B95"));
    EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR "/qml/Theme.qml")).contains(QStringLiteral("alma: \"#009B95\"")));
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/ModeSection.qml"}) {
        EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml)).contains(QStringLiteral("alma: \"alma\"")))
            << qml << ": the CSV id (DESIGN 4b)";
    }
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/Dashboard.qml", "/qml/BoardsGroup.qml"}) {
        EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml)).contains(QStringLiteral("\"minimaxCode\", \"alma\"]")))
            << qml << ": the source order (Linux has no Qianwen Go)";
    }

    const auto table = QJsonDocument::fromJson(readText(QStringLiteral(AGENTSPEED_SPEC_DIR "/strings.json")).toUtf8()).object();
    for (const char* language : {"zh-Hant", "zh-Hans", "en", "ja"}) {
        SCOPED_TRACE(language);
        EXPECT_EQ(table.value(QStringLiteral("source.alma")).toObject().value(QLatin1String(language)).toString(), QStringLiteral("Alma"));
        const auto hint = table.value(QStringLiteral("settings.sources.almaHint")).toObject().value(QLatin1String(language)).toString();
        EXPECT_TRUE(hint.contains(QStringLiteral("chat_threads.db")));
    }
}
