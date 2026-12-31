#include "agentspeed/alma_history.hpp"

#include <algorithm>
#include <iterator>
#include <set>

#include "agentspeed/fs_util.hpp"
#include "agentspeed/history.hpp"

namespace agentspeed::history {

namespace {

// The calls of these dates.
std::map<std::string, std::vector<ParsedResponse>> callsOn(const std::set<std::string>& dates, const alma::Database& database) {
    std::map<std::string, std::vector<ParsedResponse>> out;
    const auto& path = database.path();
    const auto providers = database.providers();
    const auto add = [](std::vector<ParsedResponse>& to, std::optional<ParsedResponse> call) {
        if (call) to.push_back(std::move(*call));
    };
    for (const auto& op : database.ops(alma::Selection::all())) {
        if (!op.date || !dates.contains(*op.date) || providers.isOtherAgent(op.providerId)) continue;
        auto& calls = out[*op.date];
        const auto steps = database.stepsOf(op.id);
        for (const auto& step : steps) add(calls, alma::callOf(step, op, providers, path));
        add(calls, alma::deletedStepsOf(op, steps, providers, path));
    }
    auto rows = database.auxRows(alma::Selection::all(), &dates);
    auto usage = database.usageRows(alma::Selection::all(), &dates);
    std::move(usage.begin(), usage.end(), std::back_inserter(rows));
    for (const auto& row : rows) {
        if (!providers.isOtherAgent(alma::splitModel(row.model).second)) add(out[*row.date], alma::callOf(row, providers, path));
    }
    return out;
}

}  // namespace

std::pair<std::int64_t, std::int64_t> AlmaPlanner::identity(const alma::DateStats& stats) {
    const auto text = std::to_string(stats.ops) + "|" + std::to_string(stats.stepCount) + "|" + std::to_string(stats.steps) + "|" +
                      std::to_string(stats.aux) + "|" + std::to_string(stats.usage);
    return {stats.rows(), static_cast<std::int64_t>(fnv1a(text))};
}

const std::map<std::string, alma::DateStats>& AlmaPlanner::datesOf(const alma::Database& database) {
    const auto stamp = sqlite::stampOf(database.path()).value_or(sqlite::DatabaseStamp{});
    const auto file = fsx::statOf(database.path()).value_or(fsx::Stat{});
    const auto known = counted_.find(database.path());
    if (known != counted_.end() && known->second.stamp == stamp && known->second.device == file.device && known->second.inode == file.inode) {
        return known->second.dates;
    }
    auto dates = database.dateStats();
    return counted_.insert_or_assign(database.path(), Counted{stamp, file.device, file.inode, std::move(dates)}).first->second.dates;
}

std::vector<AlmaDate> AlmaPlanner::plan(const std::vector<std::string>& roots,
                                        const std::function<bool(const std::string&, std::int64_t, std::int64_t)>& unchanged) {
    discovered_ = 0;
    unreadable_ = 0;
    std::vector<AlmaDate> planned;
    for (const auto& path : alma::databases(roots)) {
        ++discovered_;
        try {
            const auto database = alma::Database::open(path);
            database.snapshot([&] {
                std::vector<AlmaDate> changed;
                std::set<std::string> dates;
                for (const auto& [date, stats] : datesOf(database)) {
                    const auto [size, modified] = identity(stats);
                    auto key = path + "#" + date;
                    if (unchanged(key, size, modified)) continue;
                    changed.push_back({std::move(key), {}, size, modified});
                    dates.insert(date);
                }
                if (dates.empty()) return;
                auto calls = callsOn(dates, database);
                auto date = dates.begin();
                for (auto& entry : changed) entry.responses = std::move(calls[*date++]);
                std::move(changed.begin(), changed.end(), std::back_inserter(planned));
            });
        } catch (const alma::UnsupportedSchema&) {
        } catch (const sqlite::Error&) {
            ++unreadable_;
        }
    }
    return planned;
}

}  // namespace agentspeed::history
