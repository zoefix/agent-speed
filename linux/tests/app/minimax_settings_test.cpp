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

// MiniMax Code in the app (DESIGN 1, 4b, 5): its colour, CSV id, settings group, location list and strings.
// The Qt application, its settings and the home folder come from source_location_settings_test.cpp's environment.
using namespace agentspeed;

namespace {

class MiniMaxSettings : public ::testing::Test {
protected:
    void SetUp() override { QSettings().clear(); }
    void TearDown() override {
        QSettings().clear();
        for (const char* folder : {"/.minimax", "/.minimax-work", "/minimax-test"}) QDir(home() + QLatin1String(folder)).removeRecursively();
    }
    static QString home() { return qEnvironmentVariable("HOME"); }
    // A data folder with its runtime database (an empty file is enough to be found).
    static QString dataFolder(const QString& relative) {
        const auto folder = home() + QLatin1Char('/') + relative;
        QDir().mkpath(folder + QStringLiteral("/v2/sqlite"));
        QFile database(folder + QStringLiteral("/v2/sqlite/runtime-state.sqlite"));
        EXPECT_TRUE(database.open(QIODevice::WriteOnly));
        return folder;
    }
    static QString readText(const QString& path) {
        QFile file(path);
        EXPECT_TRUE(file.open(QIODevice::ReadOnly)) << path.toStdString();
        return QString::fromUtf8(file.readAll());
    }
};

}  // namespace

TEST_F(MiniMaxSettings, TheSourceSitsAfterCommandCodeWithItsOwnListAndCaption) {
    {
        QSettings settings;
        settings.setValue(QStringLiteral("sources/disabled"), QStringList{QStringLiteral("hermes")});
    }
    Preferences prefs;
    EXPECT_TRUE(prefs.sourceEnabled(QStringLiteral("minimaxCode"))) << "on for settings saved before it";
    EXPECT_EQ(prefs.sourceLocations()[RootFamily::MiniMaxCode], LocationList{DataLocation::automaticEntry()});
    EXPECT_TRUE(prefs.monitorConfig().enabled.contains(SourceKind::MiniMaxCode));
    prefs.setSourceEnabled(QStringLiteral("minimaxCode"), false);
    const auto stored = Preferences().monitorConfig().enabled;
    EXPECT_FALSE(stored.contains(SourceKind::MiniMaxCode)) << "persisted";
    EXPECT_TRUE(stored.contains(SourceKind::CommandCode)) << "its own switch";

    SourceLocationsView view(prefs);
    const auto groups = view.groups();
    ASSERT_GE(groups.size(), 2);
    const auto group = groups[groups.size() - 2].toMap();
    EXPECT_EQ(group.value(QStringLiteral("list")).toString(), QStringLiteral("minimaxCode"));
    EXPECT_EQ(group.value(QStringLiteral("sources")).toStringList(), QStringList{QStringLiteral("minimaxCode")});
    EXPECT_EQ(group.value(QStringLiteral("hint")).toString(), QStringLiteral("settings.sources.minimaxCodeHint"));
    EXPECT_FALSE(group.value(QStringLiteral("acceptsFile")).toBool());
}

// The automatic entry names `~/.minimax`; it is there once a database of the data folder or of a profile folder is.
TEST_F(MiniMaxSettings, TheAutomaticEntryNamesTheDataFolder) {
    Preferences prefs;
    SourceLocationsView view(prefs);
    QDir().mkpath(home() + QStringLiteral("/.minimax"));
    auto row = view.entries(QStringLiteral("minimaxCode")).front().toMap();
    EXPECT_TRUE(row.value(QStringLiteral("automatic")).toBool());
    EXPECT_EQ(row.value(QStringLiteral("path")).toString(), QStringLiteral("~/.minimax"));
    EXPECT_FALSE(row.value(QStringLiteral("exists")).toBool()) << "a data folder without its database is not found";
    dataFolder(QStringLiteral(".minimax-work"));
    row = view.entries(QStringLiteral("minimaxCode")).front().toMap();
    EXPECT_TRUE(row.value(QStringLiteral("exists")).toBool()) << "a profile's database";
    EXPECT_TRUE(row.value(QStringLiteral("canReveal")).toBool());
    EXPECT_EQ(row.value(QStringLiteral("lines")).toList().size(), 1) << "named by the data folder alone";
}

// Add Folder… takes a data folder, its `v2` folder or its `v2/sqlite` folder; the three are one location, and the
// automatic entry's folders are refused.
TEST_F(MiniMaxSettings, AddFolderAcceptsTheDataFolderOrItsDatabaseFolders) {
    Preferences prefs;
    SourceLocationsView view(prefs);
    QString reason;
    QObject::connect(&view, &SourceLocationsView::refused, [&](const QString&, const QString& why, const QString&) { reason = why; });

    const auto data = dataFolder(QStringLiteral(".minimax"));
    view.add(QStringLiteral("minimaxCode"), data + QStringLiteral("/v2"));
    EXPECT_EQ(reason, QStringLiteral("alreadyDefault"));
    reason.clear();
    const auto profile = dataFolder(QStringLiteral(".minimax-work"));
    view.add(QStringLiteral("minimaxCode"), profile + QStringLiteral("/v2/sqlite"));
    EXPECT_EQ(reason, QStringLiteral("alreadyDefault")) << "the automatic entry reads every profile folder";
    const auto other = dataFolder(QStringLiteral("minimax-test/data"));
    view.add(QStringLiteral("minimaxCode"), other);
    EXPECT_EQ(view.entries(QStringLiteral("minimaxCode")).size(), 2);
    reason.clear();
    view.add(QStringLiteral("minimaxCode"), other + QStringLiteral("/v2/sqlite"));
    EXPECT_EQ(reason, QStringLiteral("alreadyListed"));
    EXPECT_EQ(prefs.monitorConfig().locations.miniMaxRoots.back(), minimax::Root::location(other.toStdString()));
}

TEST_F(MiniMaxSettings, ColorCsvIdAndStrings) {
    EXPECT_EQ(sourceColor(QStringLiteral("minimaxCode")).name().toUpper(), QStringLiteral("#D10065"));
    EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR "/qml/Theme.qml")).contains(QStringLiteral("minimaxCode: \"#D10065\"")));
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/ModeSection.qml"}) {
        EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml)).contains(QStringLiteral("minimaxCode: \"minimax-code\"")))
            << qml << ": the CSV id (DESIGN 4b)";
    }
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/Dashboard.qml", "/qml/BoardsGroup.qml"}) {
        EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml)).contains(QStringLiteral("\"commandCode\", \"minimaxCode\",")))
            << qml << ": the source order (Linux has no Qianwen Go)";
    }

    const auto table = QJsonDocument::fromJson(readText(QStringLiteral(AGENTSPEED_SPEC_DIR "/strings.json")).toUtf8()).object();
    for (const char* language : {"zh-Hant", "zh-Hans", "en", "ja"}) {
        SCOPED_TRACE(language);
        EXPECT_EQ(table.value(QStringLiteral("source.minimaxCode")).toObject().value(QLatin1String(language)).toString(), QStringLiteral("MiniMax Code"));
        const auto hint = table.value(QStringLiteral("settings.sources.minimaxCodeHint")).toObject().value(QLatin1String(language)).toString();
        EXPECT_TRUE(hint.contains(QStringLiteral("~/.minimax")));
        EXPECT_TRUE(hint.contains(QStringLiteral("v2/sqlite")));
    }
}
