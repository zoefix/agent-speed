#include <gtest/gtest.h>

#include <fstream>

#include "agentspeed/discovery.hpp"
#include "agentspeed/gemini_parser.hpp"
#include "fixture_support.hpp"

namespace {

using namespace agentspeed;

struct CodelySink : ResponseSink {
    std::vector<ParsedResponse> responses;
    std::vector<bool> completions;

    void onResponse(const ParsedResponse& response, bool completion) override {
        responses.push_back(response);
        completions.push_back(completion);
    }
};

CodelySink read(GeminiParser& parser) {
    CodelySink sink;
    std::ifstream file(parser.agentId());
    std::string line;
    while (std::getline(file, line)) parser.feed(line, sink);
    return sink;
}

TEST(Codely, TheChildKnowsItsModelBeforeTheFirstResponse) {
    const auto path = fixtures::fixtureDir() / "codely/tmp/project/chats/child.jsonl";
    Deduper deduper;
    GeminiParser parser(path.string(), deduper, true);
    std::ifstream file(path);
    std::string line;
    CodelySink sink;
    for (int i = 0; i < 3; ++i) {
        ASSERT_TRUE(std::getline(file, line));
        parser.feed(line, sink);
    }
    EXPECT_TRUE(parser.isSubagent());
    EXPECT_EQ(parser.phase(), Phase::Generating);
    EXPECT_EQ(parser.model(), "codely-core");
    EXPECT_TRUE(sink.responses.empty());
}

TEST(Codely, JournalUpsertsCallsAndLinksItsChild) {
    const auto root = fixtures::fixtureDir() / "codely/tmp";
    const auto main = root / "project/chats/root.jsonl", child = root / "project/chats/child.jsonl";
    Deduper deduper;
    GeminiParser parentParser(main.string(), deduper, true), childParser(child.string(), deduper, true);
    const auto result = read(parentParser);
    ASSERT_EQ(result.responses.size(), 3U);
    EXPECT_EQ(result.completions, (std::vector<bool>{true, false, true}));
    EXPECT_EQ(result.responses[0].key, "codely:call");
    EXPECT_EQ(result.responses[1].key, "codely:call");
    EXPECT_EQ(result.responses[2].key, "codely:answer");
    EXPECT_EQ(result.responses[0].tokens.input, 105);
    EXPECT_EQ(result.responses[1].tokens.input, 115);
    EXPECT_EQ(result.responses[1].tokens.output, 53);
    for (const auto& response : result.responses) {
        EXPECT_EQ(response.source, SourceKind::Codely);
        EXPECT_EQ(response.startMs, response.endMs - 2000);
        EXPECT_FALSE(response.firstMs);
    }
    EXPECT_EQ(parentParser.phase(), Phase::Idle);
    EXPECT_EQ(parentParser.malformedLines(), 0);

    const auto children = read(childParser);
    ASSERT_EQ(children.responses.size(), 1U);
    EXPECT_EQ(children.responses[0].key, "codely:child-answer");
    EXPECT_TRUE(childParser.isSubagent());
    const auto links = parent_links::resolve({parentParser.link(), childParser.link()});
    ASSERT_TRUE(links.contains(child.string()));
    EXPECT_EQ(links.at(child.string()), main.string());
    EXPECT_EQ(discovery::enumerate(root.string(), RootFamily::Codely).size(), 2U);
}

}  // namespace
