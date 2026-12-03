import AgentSpeedCore
import Foundation

/// Runs the system usage sampler while something shows its values (METRICS 12.1, DESIGN 15): the menu bar block (its
/// switch on and the display mode not glyph only) or the open dashboard. Otherwise nothing is read.
@MainActor
final class SystemUsageController {
    private let model: AppModel
    private let monitor: SystemUsageMonitor
    private var loop: ObservationLoop?

    init(model: AppModel) {
        self.model = model
        monitor = SystemUsageMonitor(store: model.systemUsage)
    }

    func start() {
        loop = ObservationLoop { [weak self] in self?.updateDemand() }
    }

    func updateDemand() {
        monitor.setDemand(Self.isShown(model))
    }

    func stop() {
        loop?.cancel()
        loop = nil
        monitor.stop()
    }

    static func isShown(_ model: AppModel) -> Bool {
        model.isDashboardShown || StatusItemSystem.isShown(model.settings)
    }
}
