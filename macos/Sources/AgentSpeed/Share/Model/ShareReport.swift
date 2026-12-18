import AgentSpeedCore
import Foundation

/// One agent's usage over a card's days (SHARE 2), summed over every host.
struct ShareAgentUsage: Equatable, Sendable {
    let source: SourceKind
    var tokens = 0
    var output = 0
    var requests = 0
    var costMicroUsd: Int64 = 0
    var activeDays = 0
}

/// One model's usage over a card's days; history keeps output and cost per model, not input.
struct ShareModelUsage: Equatable, Sendable {
    let model: String
    var name: String
    var vendor: String?
    var output = 0
    var requests = 0
    var costMicroUsd: Int64 = 0
}

/// A model vendor's share, for picking the card's character (SHARE 4).
struct ShareVendorUsage: Equatable, Sendable {
    let vendor: String
    var costMicroUsd: Int64 = 0
    var output = 0
}

/// Everything a card shows, before it is put into words (SHARE 2).
struct ShareReport: Equatable, Sendable {
    let period: SharePeriod
    /// The one agent a per-agent career card covers; nil for every agent.
    let source: SourceKind?
    var tokens = 0
    var input = 0
    var output = 0
    var requests = 0
    var costMicroUsd: Int64 = 0
    /// Days of the counted range with any usage.
    var activeDays = 0
    var firstDay: DayKey?
    var lastDay: DayKey?
    var measuredOutput = 0
    var measuredMs: Int64 = 0
    /// Agents by tokens, most first.
    var agents: [ShareAgentUsage] = []
    /// Models by cost then output, most first.
    var models: [ShareModelUsage] = []
    /// Vendors by cost then output, most first.
    var vendors: [ShareVendorUsage] = []

    var isEmpty: Bool { tokens == 0 && requests == 0 }

    var averageSpeed: Double? {
        measuredMs > 0 ? Double(measuredOutput) / (Double(measuredMs) / 1000) : nil
    }

    /// The agent that used the most (SHARE 3): highest API-equivalent cost, then most tokens.
    var champion: SourceKind? {
        if let source { return isEmpty ? nil : source }
        return agents.max { ($0.costMicroUsd, $0.tokens) < ($1.costMicroUsd, $1.tokens) }?.source
    }
}

enum ShareReportBuilder {
    /// Sums `usage` over the counted days of `period` (every host), for one agent or all of them.
    static func build(_ usage: [DailyUsage], period: SharePeriod, source: SourceKind? = nil, today: DayKey,
                      prices: PriceTable?) -> ShareReport {
        var report = ShareReport(period: period, source: source)
        guard let counted = period.counted(today: today) else { return report }
        var agents: [SourceKind: ShareAgentUsage] = [:]
        var agentDays: [SourceKind: Set<Int>] = [:]
        var models: [String: ShareModelUsage] = [:]
        var days = Set<Int>()
        for record in usage {
            guard source == nil || record.source == source, HistoryAggregator.hasUsage(record),
                  let day = DayKey(record.day), day >= counted.start, day <= counted.end else { continue }
            let tokens = record.totals.total
            let cost = record.cost?.costMicroUsd ?? 0
            report.tokens = report.tokens.plus(tokens)
            report.input = report.input.plus(record.totals.input)
            report.output = report.output.plus(record.totals.output)
            report.requests = report.requests.plus(record.totals.requests)
            report.costMicroUsd = report.costMicroUsd.plus(cost)
            report.measuredOutput = report.measuredOutput.plus(record.measuredOutput)
            report.measuredMs += record.measuredMs
            days.insert(day.ordinal)
            report.firstDay = min(report.firstDay ?? day, day)
            report.lastDay = max(report.lastDay ?? day, day)

            var agent = agents[record.source] ?? ShareAgentUsage(source: record.source)
            agent.tokens = agent.tokens.plus(tokens)
            agent.output = agent.output.plus(record.totals.output)
            agent.requests = agent.requests.plus(record.totals.requests)
            agent.costMicroUsd = agent.costMicroUsd.plus(cost)
            agents[record.source] = agent
            agentDays[record.source, default: []].insert(day.ordinal)

            for model in record.models where model.output > 0 || model.requests > 0 {
                let key = model.model.trimmingCharacters(in: .whitespacesAndNewlines)
                var entry = models[key] ?? {
                    let resolved = CharacterVendors.resolve(model: key.isEmpty ? nil : key, source: record.source, prices: prices)
                    return ShareModelUsage(model: key, name: resolved.name ?? key, vendor: resolved.vendor)
                }()
                entry.output = entry.output.plus(model.output)
                entry.requests = entry.requests.plus(model.requests)
                entry.costMicroUsd = entry.costMicroUsd.plus(model.cost?.costMicroUsd ?? 0)
                models[key] = entry
            }
        }
        report.activeDays = days.count
        report.agents = agents.values.map { agent in
            var agent = agent
            agent.activeDays = agentDays[agent.source]?.count ?? 0
            return agent
        }.sorted { ($0.tokens, $0.costMicroUsd, $1.source.rawValue) > ($1.tokens, $1.costMicroUsd, $0.source.rawValue) }
        report.models = models.values.sorted { lhs, rhs in
            (lhs.costMicroUsd, lhs.output, rhs.model) > (rhs.costMicroUsd, rhs.output, lhs.model)
        }
        var vendors: [String: ShareVendorUsage] = [:]
        for model in report.models {
            guard let vendor = model.vendor else { continue }
            var entry = vendors[vendor] ?? ShareVendorUsage(vendor: vendor)
            entry.costMicroUsd = entry.costMicroUsd.plus(model.costMicroUsd)
            entry.output = entry.output.plus(model.output)
            vendors[vendor] = entry
        }
        report.vendors = vendors.values.sorted { lhs, rhs in
            (lhs.costMicroUsd, lhs.output, rhs.vendor) > (rhs.costMicroUsd, rhs.output, lhs.vendor)
        }
        return report
    }

    /// The first day any agent (or `source`) has usage.
    static func firstDay(_ usage: [DailyUsage], source: SourceKind? = nil) -> DayKey? {
        usage.lazy
            .filter { (source == nil || $0.source == source) && HistoryAggregator.hasUsage($0) }
            .compactMap { DayKey($0.day) }
            .min()
    }
}

private extension FixedWidthInteger {
    /// Sum that sticks at the type's bounds instead of trapping.
    func plus(_ other: Self) -> Self {
        let (sum, overflow) = addingReportingOverflow(other)
        return overflow ? (other > 0 ? .max : .min) : sum
    }
}
