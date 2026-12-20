import Foundation

/// Socket callbacks can arrive on time while the test executor is busy running other suites.
/// Check the arrival time, even if the waiting task resumes after its deadline.
final class StateBox<Value: Sendable>: @unchecked Sendable {
    private let lock = NSLock()
    private var values: [(at: ContinuousClock.Instant, value: Value)] = []

    func set(_ value: Value) { lock.withLock { values.append((.now, value)) } }

    var all: [Value] { lock.withLock { values.map(\.value) } }

    struct Timeout: Error {}

    func wait(until match: (Value) -> Bool, seconds: Double = 8) async throws -> Value {
        let deadline = ContinuousClock.now + .seconds(seconds)
        while true {
            if let found = lock.withLock({ values.last { $0.at <= deadline && match($0.value) } }) {
                return found.value
            }
            guard ContinuousClock.now < deadline else { throw Timeout() }
            try await Task.sleep(for: .milliseconds(15))
        }
    }
}
