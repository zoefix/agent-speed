#pragma once

#include <QString>
#include <cstdint>

#include "agentspeed/system_usage_sampler.hpp"

class SystemUsageService;

// Development aid for screenshots: AGENT_SPEED_SYSTEM_PREVIEW=busy|started|saturated|failed shows a fixed minute in
// place of this computer's readings; AGENT_SPEED_SYSTEM_POINTER=<0–1> puts a pointer over the charts.
namespace system_usage_preview {

// busy: idle with spikes and a 20 s build; started: the first 12 s; saturated: both above 90 %; failed: busy with one
// failed read. Empty for another name.
agentspeed::system_usage::Snapshot scenario(const QString& name, std::int64_t nowMs);

void applyFromEnvironment(SystemUsageService& service);

}  // namespace system_usage_preview
