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

// OpenBitFun in the app (DESIGN 1, 4b, 5): its colour, CSV id, settings group, location list and strings.
// The Qt application, its settings and the home folder come from source_location_settings_test.cpp's environment.
using namespace agentspeed;

namespace {

class OpenBitFunSettings : public ::testing::Test {
protected:
    void SetUp() override { QSettings().clear(); }
    void TearDown() override {
        QSettings().clear();
        for (const char* folder : {"/.config/openbitfun", "/.openbitfun", "/openbitfun-test"}) QDir(home() + QLatin1String(folder)).removeRecursively();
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

TEST_F(OpenBitFunSettings, TheSourceSitsAfterCodeBuddyCodeWithItsOwnListAndCaption) {
    {
        QSettings settings;
        settings.setValue(QStringLiteral("sources/disabled"), QStringList{QStringLiteral("hermes")});
    }
    Preferences prefs;
    EXPECT_TRUE(prefs.sourceEnabled(QStringLiteral("openbitfun"))) << "on for settings saved before it";
    EXPECT_EQ(prefs.sourceLocations()[RootFamily::OpenBitFun], LocationList{DataLocation::automaticEntry()});
    EXPECT_TRUE(prefs.monitorConfig().enabled.contains(SourceKind::OpenBitFun));
    prefs.setSourceEnabled(QStringLiteral("openbitfun"), false);
    const auto stored = Preferences().monitorConfig().enabled;
    EXPECT_FALSE(stored.contains(SourceKind::OpenBitFun)) << "persisted";
    EXPECT_TRUE(stored.contains(SourceKind::CodeBuddyCode)) << "its own switch";

    SourceLocationsView view(prefs);
    const auto groups = view.groups();
    ASSERT_GE(groups.size(), 2);
    const auto group = groups[groups.size() - 2].toMap();
    EXPECT_EQ(group.value(QStringLiteral("list")).toString(), QStringLiteral("openbitfun"));
    EXPECT_EQ(group.value(QStringLiteral("sources")).toStringList(), QStringList{QStringLiteral("openbitfun")});
    EXPECT_EQ(group.value(QStringLiteral("hint")).toString(), QStringLiteral("settings.sources.openbitfunHint"));
    EXPECT_FALSE(group.value(QStringLiteral("acceptsFile")).toBool());
}

// The automatic entry names the ledger and the home; each is there once its folder exists.
TEST_F(OpenBitFunSettings, TheAutomaticEntryNamesTheLedgerAndTheHome) {
    Preferences prefs;
    SourceLocationsView view(prefs);
    auto row = view.entries(QStringLiteral("openbitfun")).front().toMap();
    EXPECT_TRUE(row.value(QStringLiteral("automatic")).toBool());
    const auto lines = row.value(QStringLiteral("lines")).toList();
    ASSERT_EQ(lines.size(), 2);
    EXPECT_EQ(lines[0].toMap().value(QStringLiteral("text")).toString(), QStringLiteral("~/.config/openbitfun/data/token_usage/records"));
    EXPECT_EQ(lines[1].toMap().value(QStringLiteral("text")).toString(), QStringLiteral("~/.openbitfun"));
    EXPECT_FALSE(row.value(QStringLiteral("exists")).toBool());
    scratch(QStringLiteral(".openbitfun"));
    row = view.entries(QStringLiteral("openbitfun")).front().toMap();
    EXPECT_TRUE(row.value(QStringLiteral("exists")).toBool()) << "a home alone is found";
    EXPECT_TRUE(row.value(QStringLiteral("canReveal")).toBool());
    EXPECT_FALSE(row.value(QStringLiteral("lines")).toList()[0].toMap().value(QStringLiteral("readable")).toBool());
    EXPECT_TRUE(row.value(QStringLiteral("lines")).toList()[1].toMap().value(QStringLiteral("readable")).toBool());
}

// Add Folder… takes the user data folder, its `data/token_usage` folder or a home.
TEST_F(OpenBitFunSettings, AddFolderAcceptsTheUserDataFolderItsTokenUsageFolderOrAHome) {
    Preferences prefs;
    SourceLocationsView view(prefs);
    QString reason;
    QObject::connect(&view, &SourceLocationsView::refused, [&](const QString&, const QString& why, const QString&) { reason = why; });

    scratch(QStringLiteral(".config/openbitfun/data/token_usage/records"));
    view.add(QStringLiteral("openbitfun"), home() + QStringLiteral("/.config/openbitfun"));
    EXPECT_EQ(reason, QStringLiteral("alreadyDefault")) << "the user data folder names the automatic ledger";
    reason.clear();
    const auto other = scratch(QStringLiteral("openbitfun-test/user"));
    QDir().mkpath(other + QStringLiteral("/data/token_usage/records"));
    view.add(QStringLiteral("openbitfun"), other);
    EXPECT_EQ(view.entries(QStringLiteral("openbitfun")).size(), 2);
    view.add(QStringLiteral("openbitfun"), other + QStringLiteral("/data/token_usage"));
    EXPECT_EQ(reason, QStringLiteral("alreadyListed")) << "both name one ledger";
    const auto obfHome = scratch(QStringLiteral("openbitfun-test/home/projects"));
    view.add(QStringLiteral("openbitfun"), home() + QStringLiteral("/openbitfun-test/home"));
    const auto roots = prefs.monitorConfig().locations.openBitFunRoots;
    ASSERT_EQ(roots.size(), 4u);
    EXPECT_EQ(roots[2], openbitfun::Root::location(other.toStdString()));
    EXPECT_EQ(roots[3], openbitfun::Root::location((home() + QStringLiteral("/openbitfun-test/home")).toStdString()));
    EXPECT_TRUE(view.entries(QStringLiteral("openbitfun")).back().toMap().value(QStringLiteral("exists")).toBool());
    (void)obfHome;
}

TEST_F(OpenBitFunSettings, ColorCsvIdAndStrings) {
    EXPECT_EQ(sourceColor(QStringLiteral("openbitfun")).name().toUpper(), QStringLiteral("#F637F6"));
    EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR "/qml/Theme.qml")).contains(QStringLiteral("openbitfun: \"#F637F6\"")));
    // The CSV id is the source id itself (DESIGN 4b): no other code is mapped for it.
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/ModeSection.qml"}) {
        const auto text = readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml));
        EXPECT_TRUE(text.contains(QStringLiteral("(codes[id] || id)")) || text.contains(QStringLiteral("(codes[section.source] || section.source)"))) << qml;
        EXPECT_FALSE(text.contains(QStringLiteral("openbitfun:"))) << qml;
    }
    for (const auto* qml : {"/qml/HistoryWindow.qml", "/qml/Dashboard.qml", "/qml/BoardsGroup.qml"}) {
        EXPECT_TRUE(readText(QStringLiteral(AGENTSPEED_APP_DIR) + QLatin1String(qml)).contains(QStringLiteral("\"codebuddyCode\", \"openbitfun\"")))
            << qml << ": the source order";
    }

    const auto table = QJsonDocument::fromJson(readText(QStringLiteral(AGENTSPEED_SPEC_DIR "/strings.json")).toUtf8()).object();
    for (const char* language : {"zh-Hant", "zh-Hans", "en", "ja"}) {
        SCOPED_TRACE(language);
        EXPECT_EQ(table.value(QStringLiteral("source.openbitfun")).toObject().value(QLatin1String(language)).toString(), QStringLiteral("OpenBitFun"));
        const auto hint = table.value(QStringLiteral("settings.sources.openbitfunHint")).toObject().value(QLatin1String(language)).toString();
        EXPECT_TRUE(hint.contains(QStringLiteral("~/.config/openbitfun")));
        EXPECT_TRUE(hint.contains(QStringLiteral("~/.openbitfun")));
    }
}
