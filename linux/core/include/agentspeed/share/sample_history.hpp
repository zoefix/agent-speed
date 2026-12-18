#pragma once

#include <cstdint>
#include <vector>

#include "agentspeed/history.hpp"

namespace agentspeed::share {

// Plausible daily history for screenshots and development, the same days as macOS `PreviewHistory.days` (same seed,
// same draws, priced with the bundled table): `count` days ending on `today` (days from 1970-01-01).
std::vector<history::DailyUsage> sampleHistory(std::int64_t today, int count = 120);

}  // namespace agentspeed::share
