#include <gtest/gtest.h>

#include <string>
#include <vector>

#include "agentspeed/line_splitter.hpp"

using agentspeed::LineSplitter;

// Issue #132: thousands of files each have a splitter, so a long line must not leave its buffer behind.
TEST(LineSplitter, ALongLineInPiecesGivesItsBufferBack) {
    LineSplitter lines;
    std::vector<std::size_t> sizes;
    const auto onLine = [&](std::string_view line) { sizes.push_back(line.size()); };
    const std::string half(300'000, 'x');
    lines.feed(half, onLine);
    EXPECT_GE(lines.bufferCapacity(), half.size());
    lines.feed(half + "\nshort\ntail", onLine);
    EXPECT_EQ(sizes, (std::vector<std::size_t>{600'000, 5}));
    EXPECT_LE(lines.bufferCapacity(), 8192u);
    EXPECT_TRUE(lines.hasPartial());
    lines.feed("\n", onLine);
    EXPECT_EQ(sizes.back(), 4u);
}
