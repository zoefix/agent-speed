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

// Command Code in the app (DESIGN 1, 4b, 5): its colour, CSV id, settings group, location list and strings.
// The Qt application, its settings and the home folder come from source_location_settings_test.cpp's environment.
using namespace agentspeed;

namespace {

class CommandCodeSettings : public ::testing::Test {
protected:
    void SetUp() override { QSettings().clear(); }
    void TearDown() override {
        QSettings().clear();
        for (const char* folder : {"/.commandcode", "/commandcode-test"}) QDir(home() + QLatin1String(folder)).removeRecursively();
    }
    static QString home() { return qEnvironmentVariable("HOME"); }
    static QString scratch(const QString& relative) {
        const auto path = home() + QLatin1Char('/') + relative;
        QDir().mkpath(path);
        return path;
    }
    static QString readText(const QString& path) {
        QFile file(path);
        EXPECT_TRUE(file.open(QIODevice::ReadOnly)) << path.toStdString();
        return QString::fromUtf8(file.readAll());
    }
};

}  // namespace

TEST_F(CommandCodeSettings, TheSourceSitsAfterOpenBitFunWithItsOwnListAndCaption) {
    {
        QSettings settings;
        settings.setValue(QStringLiteral("sources/disabled"), QStringList{QStringLiteral("hermes")});
    }
    Preferences prefs;
    EXPECT_TRUE(prefs.sourceEnabled(QStringLiteral("commandCode"))) << "on for settings saved before it";
    EXPECT_EQ(prefs.sourceLocations()[RootFamily::CommandCode], LocationList{DataLocation::automaticEntry()});
    EXPECT_TRUE(prefs.monitorConfig().enabled.contains(SourceKind::CommandCode));
    prefs.setSourceEnabled(QStringLiteral("commandCode"), false);
    const auto stored = Preferences().monitorConfig().enabled;
    EXPECT_FALSE(stored.contains(SourceKind::CommandCode)) << "persisted";
    EXPECT_TRUE(stored.contains(SourceKind::OpenBitFun)) << "its own switch";

    SourceLocationsView view(prefs);
    const auto groups = view.groups();
    ASSERT_GE(groups.size(), 2);
    const auto group = groups[groups.size() - 2].toMap();
    EXPECT_EQ(group.value(QStringLiteral("list")).toString(), QStringLiteral("commandCode"));
    EXPECT_EQ(group.value(QStringLiteral("sources")).toStringList(), QStringList{QStringLiteral("commandCode")});
    EXPECT_EQ(group.value(QStringLiteral("hint")).toString(), QStringLiteral("settings.sources.commandCodeHint"));
    EXPECT_FALSE(group.value(QStringLiteral("acceptsFile")).toBool());
}

// The automatic entry names `~/.commandcode/projects`; it is there once that folder exists.
TEST_F(CommandCodeSettings, TheAutomaticEntryNamesTheProjectsFolder) {
    Preferences prefs;
    SourceLocationsView view(prefs);
    scratch(QStringLiteral(".commandcode"));
    auto row = view.entries(QStringLiteral("commandCode")).front().toMap();
    EXPECT_TRUE(row.value(QStringLiteral("automatic")).toBool());
    EXPECT_EQ(row.value(QStringLiteral("path")).toString(), QStringLiteral("~/.commandcode/projects"));
    EXPECT_FALSE(row.value(QStringLiteral("exists")).toBool()) << "a config folder without projects is not found";
    scratch(QStringLiteral(".commandcode/projects"));
    row = view.entries(QStringLiteral("commandCode")).front().toMap();
    EXPECT_TRUE(row.value(QStringLiteral("exists")).toBool());
    EXPECT_TRUE(row.value(QStringLiteral("canReveal")).toBool());
}

// Add Folder… takes a config folder or its projects folder; the two are one location.
TEST_F(CommandCodeSettings, AddFolderAcceptsTheConfigFolderOrItsProjectsFolder) {
    Preferences prefs;
    SourceLocationsView view(prefs);
    QString reason;
    QObject::connect(&view, &SourceLocationsView::refused, [&](const QString&, const QString& why, const QString&) { reason = why; });

    scratch(QStringLiteral(".commandcode/projects"));
    view.add(QStringLiteral("commandCode"), home() + QStringLiteral("/.commandcode"));
    EXPECT_EQ(reason, QStringLiteral("alreadyDefault")) << "the config folder is read as its projects folder";
    const auto other = scratch(QStringLiteral("commandcode-test/config"));
    view.add(QStringLiteral("commandCode"), other);
    EXPECT_EQ(view.entries(QStringLiteral("commandCode")).size(), 2);
    reason.clear();
    view.add(QStringLiteral("commandCode"), other + QStringLiteral("/projects"));
    EXPECT_EQ(reason, QStringLiteral("alreadyListed"));
    EXPECT_EQ(prefs.monitorConfig().locations.commandCodeRoots.back(), (other + QStringLiteral("/projects")).toStdString());
}

TEST_F(CommandCodeSettings, ColorCsvIdAndStrings) {
    EXPECT_EQ(sourceColor(QStringLiteral("commandCode")).name().toUpper(), QStringLiteral("#B675C6"));
    EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR "/qml/Theme.qml")).contains(QStringLiteral("commandCode: \"#B675C6\"")));
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/ModeSection.qml"}) {
        EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml)).contains(QStringLiteral("commandCode: \"command-code\"")))
            << qml << ": the CSV id (DESIGN 4b)";
    }
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/Dashboard.qml", "/qml/BoardsGroup.qml"}) {
        EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml)).contains(QStringLiteral("\"openbitfun\", \"commandCode\", ")))
            << qml << ": the source order";
    }

    const auto table = QJsonDocument::fromJson(readText(QStringLiteral(AGENTSPEED_SPEC_DIR "/strings.json")).toUtf8()).object();
    for (const char* language : {"zh-Hant", "zh-Hans", "en", "ja"}) {
        SCOPED_TRACE(language);
        EXPECT_EQ(table.value(QStringLiteral("source.commandCode")).toObject().value(QLatin1String(language)).toString(), QStringLiteral("Command Code"));
        const auto hint = table.value(QStringLiteral("settings.sources.commandCodeHint")).toObject().value(QLatin1String(language)).toString();
        EXPECT_TRUE(hint.contains(QStringLiteral("~/.commandcode/projects")));
        EXPECT_TRUE(hint.contains(QStringLiteral(".commandcode")));
    }
}
