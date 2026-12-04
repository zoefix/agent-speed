import Foundation
import os

/// Codex can label both OpenAI and a routed provider as "openai" in its own transcript.
/// The gateway's response ID, provider and effective tier identify the Fast requests we can price.
final class MagpieFastPricing: Sendable {
    static let local: MagpieFastPricing = {
        let config = ProcessInfo.processInfo.environment["XDG_CONFIG_HOME"].flatMap { $0.isEmpty ? nil : $0 }
            ?? FileManager.default.homeDirectoryForCurrentUser.appendingPathComponent(".config").path
        return MagpieFastPricing(logPath: (config as NSString).appendingPathComponent("magpie/usage.jsonl"))
    }()

    private struct State: Sendable {
        var tailer: FileTailer
        var fastResponses: Set<String> = []
    }

    private struct Request: Decodable {
        let responseID: String
        let agent: String
        let provider: String
        let host: String
        let tierSent: String?
        let tierServed: String?

        enum CodingKeys: String, CodingKey {
            case agent, provider, host
            case responseID = "response_id"
            case tierSent = "tier_sent"
            case tierServed = "tier_served"
        }

        var isOpenAIFast: Bool {
            guard agent == "codex", provider == "openai",
                  host == "chatgpt.com" || host == "api.openai.com" else { return false }
            // Match Magpie's estimate: prefer the upstream's tier when it reports one.
            let served = tierServed?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() ?? ""
            let sent = tierSent?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
            let effective = served.isEmpty || served == "auto" ? sent : served
            return effective == "priority" || effective == "fast"
        }
    }

    private let state: OSAllocatedUnfairLock<State>

    init(logPath: String) {
        state = OSAllocatedUnfairLock(initialState: State(tailer: FileTailer(path: logPath)))
    }

    func isFast(responseID: String) -> Bool {
        state.withLock { state in
            guard let stat = FileStat.lstat(state.tailer.path), stat.isRegularFile else { return false }
            if state.tailer.identity != stat.identity || state.tailer.offset != stat.size {
                let decoder = JSONDecoder()
                var newFastResponses: Set<String> = []
                let read = state.tailer.read { bytes in
                    guard let request = try? decoder.decode(Request.self, from: Data(bytes)),
                          request.isOpenAIFast else { return }
                    newFastResponses.insert(request.responseID)
                }
                if read.didReset { state.fastResponses.removeAll() }
                state.fastResponses.formUnion(newFastResponses)
            }
            return state.fastResponses.contains(responseID)
        }
    }
}
