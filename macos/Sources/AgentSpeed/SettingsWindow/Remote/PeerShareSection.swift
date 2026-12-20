import AgentSpeedCore
import SwiftUI

/// Settings → Remote Hosts, above the host list: this Mac can be read over SSH. On by default. Linux hosts are unchanged.
struct PeerShareSection: View {
    let model: AppModel

    var body: some View {
        let l10n = model.l10n
        let settings = model.settings
        let network = settings.networkEnabled
        let display = PeerShareText.display(network: network, enabled: settings.peerShareEnabled,
                                             phase: model.peer.phase, opening: model.peer.opening)
        Section {
            SettingToggle(title: l10n("mac.remote.share.enabled"),
                          subtitle: network ? l10n("mac.remote.share.hint") : l10n("mac.remote.share.status.networkOff"),
                          isOn: Bindable(settings).peerShareEnabled)
                .disabled(!network)
            if network, settings.peerShareEnabled, model.peer.isActive {
                statusRow(display, l10n: l10n)
            }
        } header: {
            Text(l10n("mac.remote.share"))
        } footer: {
            SectionFootnote(l10n("mac.remote.share.footnote"))
        }
    }

    private func statusRow(_ display: PeerShareText.Display, l10n: Localizer) -> some View {
        let text = PeerShareText.sentence(display, l10n: l10n)
        return HStack(alignment: .firstTextBaseline, spacing: Spacing.xs) {
            RemoteStatusDot(kind: PeerShareText.dot(display), reduceMotion: model.accessibility.reduceMotion)
                .alignmentGuide(.firstTextBaseline) { $0[VerticalAlignment.center] + 4.5 }
            Text(text)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
            Spacer(minLength: 0)
        }
        .accessibilityElement(children: .combine)
    }
}
