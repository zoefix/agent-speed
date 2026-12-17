import AgentSpeedCore
import SwiftUI

/// Qianwen Go's quota switch (DESIGN 5, *額度*; QUOTAS 9.11): the app's own cache of points and limits, on by default and
/// dimmed while the source is off. While it reads, a status line says the points and when the cache was written, or
/// that it waits for the app to fill it.
struct QianwenGoQuotaRow: View {
    let model: AppModel

    var body: some View {
        let settings = model.settings
        let l10n = model.l10n
        QuotaToggleRow(title: l10n("settings.quota.qianwenGo"), hint: l10n("settings.quota.qianwenGo.hint"),
                       isOn: Binding(get: { settings.quotaQianwenGo }, set: { settings.quotaQianwenGo = $0 })) {
            if settings.showsQuota(.qianwenGo) {
                let snapshot = model.quota.snapshot(.qianwenGo)
                HStack(alignment: .firstTextBaseline, spacing: 5) {
                    Image(systemName: snapshot == nil ? "clock" : "checkmark.circle.fill")
                        .foregroundStyle(snapshot == nil ? AnyShapeStyle(.secondary) : AnyShapeStyle(.green))
                        .frame(width: 12, height: 12)
                        .alignmentGuide(.firstTextBaseline) { $0[VerticalAlignment.center] + 4 }
                        .accessibilityHidden(true)
                    Text(Self.status(snapshot, nowMs: model.quota.clockMs, l10n: l10n))
                        .foregroundStyle(.secondary)
                        .fixedSize(horizontal: false, vertical: true)
                        .contentTransition(.opacity)
                }
                .font(.subheadline)
                .padding(.top, 2)
                .animation(Motion.fade, value: snapshot == nil)
                .transition(.opacity)
            }
        }
        .disabled(!settings.isEnabled(.qianwenGo))
    }

    /// `12,345 points left · Updated 09:41`; the time alone without points; `settings.quota.qianwenGo.waiting` while the
    /// cache was never filled.
    @MainActor
    static func status(_ snapshot: QuotaSnapshot?, nowMs: Int64, l10n: Localizer) -> String {
        guard let snapshot else { return l10n("settings.quota.qianwenGo.waiting") }
        let updated = l10n("quota.updated", AppModel.quotaTime(snapshot.observedMs, nowMs: nowMs, locale: l10n.locale))
        return snapshot.availablePoints.map { l10n.quotaPoints($0) + " · " + updated } ?? updated
    }
}
