import Foundation

/// Optional timing evidence only. A proxy row can never create usage, a session, or a completion.
final class OpenCodexTiming {
    private struct Match: Hashable {
        let model: String
        let input: Int
        let output: Int
    }

    private struct Request: Decodable {
        struct Usage: Decodable {
            let inputTokens: Int
            let outputTokens: Int
        }
        let requestId: String
        let client: String
        let model: String
        let timestamp: Int64
        let durationMs: Int64
        let firstOutputMs: Int64?
        let status: Int
        let usageStatus: String
        let usage: Usage
    }

    private let start: FileTailer.Start
    private var tail: FileTailer
    private var stamp: FileStat?
    private var ids = Set<String>()
    // Positive 5-second buckets index starts, negative buckets index ends for calls without a start.
    private var requests: [Match: [Int64: [Request]]] = [:]
    private var crowded = Set<Match>()
    private var since: Int64?

    init(path: String, live: Bool) {
        start = live ? .tail(16 << 20) : .beginning
        tail = FileTailer(path: path, start: start, maxLineBytes: 256 << 10)
    }

    func refresh(since lower: Int64?) -> Bool {
        guard let stat = FileStat.lstat(tail.path), stat.isRegularFile else {
            guard stamp != nil else { return false }
            tail = FileTailer(path: tail.path, start: start, maxLineBytes: tail.maxLineBytes)
            stamp = nil
            clear()
            return true
        }
        guard stamp != stat || since != lower else { return false }
        let decoder = JSONDecoder()
        var changed = false
        if let stamp, stamp.identity != stat.identity || stat.size <= stamp.size || since != lower {
            tail = FileTailer(path: tail.path, start: start, maxLineBytes: tail.maxLineBytes)
            clear()
            changed = true
        }
        since = lower
        let read = tail.read(onReset: {
            clear()
            changed = true
        }) { line in
            guard let item = try? decoder.decode(Request.self, from: Data(line)),
                  item.client == "unknown" || item.client == "alma",
                  item.status == 200, item.usageStatus == "reported", !item.requestId.isEmpty,
                  (1_000_000_000_000...9_999_999_999_999).contains(item.timestamp),
                  (1...ResponseTiming.maxIntervalMs).contains(item.durationMs),
                  item.timestamp + item.durationMs >= (lower ?? 0),
                  ids.insert(item.requestId).inserted else { return }
            let key = Match(model: item.model, input: item.usage.inputTokens, output: item.usage.outputTokens)
            guard !crowded.contains(key) else { return }
            for bucket in [item.timestamp / 5000, -(item.timestamp + item.durationMs) / 5000] {
                // Bound even a corrupt or replayed log. Discard the entire signature to avoid false uniqueness.
                if (requests[key]?[bucket]?.count ?? 0) >= 128 {
                    crowded.insert(key)
                    requests[key] = nil
                    break
                }
                requests[key, default: [:]][bucket, default: []].append(item)
            }
            changed = true
        }
        if !read.failed { stamp = read.stat }
        return changed
    }

    private func clear() {
        ids.removeAll()
        requests.removeAll()
        crowded.removeAll()
    }

    /// Require uniqueness in both directions. Tool steps can finish much later than their request.
    func enrich(_ calls: [AlmaDatabase.Call]) -> [ResponseRecord] {
        var matches: [Int: Request] = [:]
        var counts: [String: Int] = [:]
        for (index, call) in calls.enumerated() {
            let row = call.record
            guard let model = row.model else { continue }
            let key = Match(model: model, input: row.usage.input, output: row.usage.output)
            guard let buckets = requests[key] else { continue }
            let bucket = (row.startMs ?? call.toolStart ?? -row.endMs) / 5000
            let candidates = (bucket - 1...bucket + 1).lazy.flatMap { buckets[$0] ?? [] }
            var found = 0
            for request in candidates {
                let lag = row.endMs - (request.timestamp + request.durationMs)
                guard lag >= -250 else { continue }
                if let start = row.startMs ?? call.toolStart {
                    guard abs(start - request.timestamp) <= 5_000, call.toolStart != nil || lag <= 2_000 else { continue }
                } else if lag > 1_000 { continue }
                found += 1
                counts[request.requestId, default: 0] += 1
                matches[index] = request
            }
            if found != 1 { matches[index] = nil }
        }
        return calls.enumerated().map { index, call in
            var row = call.record
            guard let match = matches[index], counts[match.requestId] == 1 else { return row }
            row.startMs = match.timestamp
            row.endMs = match.timestamp + match.durationMs
            if let first = match.firstOutputMs, (0...match.durationMs).contains(first) {
                row.firstMs = match.timestamp + first
            }
            return row
        }
    }
}
