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

// Alma in the app (DESIGN 1, 4b, 5): its colour, settings group, location list and strings. The Qt application, its
// settings and the home folder come from source_location_settings_test.cpp's environment.
using namespace agentspeed;

namespace {

class AlmaSettings : public ::testing::Test {
protected:
    void SetUp() override { QSettings().clear(); }
    void TearDown() override {
        QSettings().clear();
        for (const auto& folder : {desktop(), server(), home() + QStringLiteral("/alma-test")}) QDir(folder).removeRecursively();
    }
    static QString home() { return qEnvironmentVariable("HOME"); }
    // The automatic folders as the environment of this process names them.
    static QString folderAt(std::size_t index) {
        return QString::fromStdString(alma::automaticFolders(processEnvironment(), home().toStdString()).at(index));
    }
    static QString desktop() { return folderAt(0); }
    static QString server() { return folderAt(1); }
    // A data folder with its chat database (an empty file is enough to be found).
    static QString dataFolder(const QString& folder) {
        QDir().mkpath(folder);
        QFile database(folder + QStringLiteral("/chat_threads.db"));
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

TEST_F(AlmaSettings, TheSourceSitsLastWithItsOwnListAndCaption) {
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
    const auto group = view.groups().back().toMap();
    EXPECT_EQ(group.value(QStringLiteral("list")).toString(), QStringLiteral("alma"));
    EXPECT_EQ(group.value(QStringLiteral("sources")).toStringList(), QStringList{QStringLiteral("alma")});
    EXPECT_EQ(group.value(QStringLiteral("hint")).toString(), QStringLiteral("settings.sources.almaHint"));
    EXPECT_FALSE(group.value(QStringLiteral("acceptsFile")).toBool());
}

// The automatic entry names the desktop app's folder and the server's, each there once it holds the database.
TEST_F(AlmaSettings, TheAutomaticEntryNamesTheDesktopAndTheServerFolder) {
    Preferences prefs;
    SourceLocationsView view(prefs);
    QDir().mkpath(desktop());
    auto row = view.entries(QStringLiteral("alma")).front().toMap();
    EXPECT_TRUE(row.value(QStringLiteral("automatic")).toBool());
    EXPECT_FALSE(row.value(QStringLiteral("exists")).toBool()) << "a data folder without its database is not found";
    auto lines = row.value(QStringLiteral("lines")).toList();
    ASSERT_EQ(lines.size(), 2);
    EXPECT_EQ(lines[0].toMap().value(QStringLiteral("full")).toString(), desktop());
    EXPECT_EQ(lines[1].toMap().value(QStringLiteral("full")).toString(), server());
    dataFolder(server());
    row = view.entries(QStringLiteral("alma")).front().toMap();
    lines = row.value(QStringLiteral("lines")).toList();
    EXPECT_TRUE(row.value(QStringLiteral("exists")).toBool());
    EXPECT_TRUE(row.value(QStringLiteral("canReveal")).toBool());
    EXPECT_FALSE(lines[0].toMap().value(QStringLiteral("readable")).toBool());
    EXPECT_TRUE(lines[1].toMap().value(QStringLiteral("readable")).toBool());
}

// Add Folder… takes a data folder; the automatic entry's folders are refused.
TEST_F(AlmaSettings, AddFolderAcceptsADataFolder) {
    Preferences prefs;
    SourceLocationsView view(prefs);
    QString reason;
    QObject::connect(&view, &SourceLocationsView::refused, [&](const QString&, const QString& why, const QString&) { reason = why; });
    view.add(QStringLiteral("alma"), dataFolder(server()));
    EXPECT_EQ(reason, QStringLiteral("alreadyDefault"));
    const auto other = dataFolder(home() + QStringLiteral("/alma-test/data"));
    view.add(QStringLiteral("alma"), other);
    EXPECT_EQ(view.entries(QStringLiteral("alma")).size(), 2);
    EXPECT_TRUE(view.entries(QStringLiteral("alma")).back().toMap().value(QStringLiteral("exists")).toBool());
    reason.clear();
    view.add(QStringLiteral("alma"), other + QStringLiteral("/"));
    EXPECT_EQ(reason, QStringLiteral("alreadyListed"));
    EXPECT_EQ(prefs.monitorConfig().locations.almaRoots.back(), other.toStdString());
}

TEST_F(AlmaSettings, ColorOrderAndStrings) {
    EXPECT_EQ(sourceColor(QStringLiteral("alma")).name().toUpper(), QStringLiteral("#007667"));
    EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR "/qml/Theme.qml")).contains(QStringLiteral("alma: \"#007667\"")));
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/Dashboard.qml", "/qml/BoardsGroup.qml"}) {
        EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml)).contains(QStringLiteral("\"alma\"]"))) << qml << ": last in the source order";
    }

    const auto table = QJsonDocument::fromJson(readText(QStringLiteral(AGENTSPEED_SPEC_DIR "/strings.json")).toUtf8()).object();
    for (const char* language : {"zh-Hant", "zh-Hans", "en", "ja"}) {
        SCOPED_TRACE(language);
        EXPECT_EQ(table.value(QStringLiteral("source.alma")).toObject().value(QLatin1String(language)).toString(), QStringLiteral("Alma"));
        const auto hint = table.value(QStringLiteral("settings.sources.almaHint")).toObject().value(QLatin1String(language)).toString();
        EXPECT_TRUE(hint.contains(QStringLiteral("chat_threads.db")));
        EXPECT_TRUE(hint.contains(QStringLiteral("~/.config/alma")));
        EXPECT_TRUE(hint.contains(QStringLiteral("~/.local/share/alma")));
    }
}
