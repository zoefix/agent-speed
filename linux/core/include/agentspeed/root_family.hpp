#pragma once

#include "agentspeed/model.hpp"

namespace agentspeed {

// The families of roots of METRICS 2; each also names one location list of METRICS 2.1 (Claude Code and Claude
// Desktop share `Claude`).
enum class RootFamily {
    Codex,
    Claude,
    DeepSeek,
    Gemini,
    Omp,
    Antigravity,
    WorkBuddy,
    WorkBuddyAi,
    OpenCode,
    ZCode,
    Kimi,
    GrokBuild,
    Pi,
    OpenClaw,
    Hermes,
    Droid,
    Devin,
    Qoder,
    QoderCli,
    CodeBuddyCode,
    OpenBitFun,
    CommandCode,
    MiniMaxCode,
    Alma,
};

RootFamily familyOf(SourceKind source);

// How a root holds its files: as its family's roots do, or, for Orca's session folder, as Antigravity stores, one per
// slot (METRICS 4.8).
enum class RootLayout { Family, OrcaSlots };

}  // namespace agentspeed
