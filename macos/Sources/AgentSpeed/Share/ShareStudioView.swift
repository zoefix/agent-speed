import AgentSpeedCore
import AppKit
import SwiftUI

/// The share window (SHARE 7): pick a report or a career card, see it exactly as it will be shared, and send it on
/// with one click.
struct ShareStudioView: View {
    @Bindable var model: ShareViewModel
    @State private var shareAnchor: NSView?

    private var l10n: Localizer { model.l10n }
    private var motion: Animation? { model.accessibility.reduceMotion ? nil : .easeOut(duration: 0.22) }

    var body: some View {
        VStack(spacing: 0) {
            kindPicker
                .padding(.top, 20)
            navigator
                .frame(height: 34)
                .padding(.top, 12)
            preview
                .padding(.horizontal, 28)
                .padding(.vertical, 16)
            Divider()
            actions
                .padding(.horizontal, 20)
                .padding(.vertical, 14)
        }
        .frame(minWidth: 600, minHeight: 680)
        .background(StudioBackdrop())
    }

    private var kindPicker: some View {
        Picker("", selection: Binding(get: { model.kind }, set: { model.select(kind: $0) })) {
            ForEach(ShareKind.allCases) { kind in
                Text(l10n(kind.titleKey)).tag(kind)
            }
        }
        .pickerStyle(.segmented)
        .labelsHidden()
        .frame(width: 400)
    }

    @ViewBuilder private var navigator: some View {
        if model.kind == .career {
            careerChips
        } else {
            HStack(spacing: 14) {
                Button { model.step(-1) } label: { arrow("chevron.left") }
                    .disabled(!model.canGoEarlier)
                    .keyboardShortcut(.leftArrow, modifiers: [])
                    .accessibilityLabel(l10n("share.period.earlier"))
                Text(model.periodLabel)
                    .font(.system(size: 13, weight: .semibold))
                    .monospacedDigit()
                    .frame(minWidth: 210)
                    .contentTransition(.numericText())
                Button { model.step(1) } label: { arrow("chevron.right") }
                    .disabled(!model.canGoLater)
                    .keyboardShortcut(.rightArrow, modifiers: [])
                    .accessibilityLabel(l10n("share.period.later"))
            }
            .buttonStyle(.borderless)
        }
    }

    /// The whole square takes the click, not only the chevron's strokes.
    private func arrow(_ symbol: String) -> some View {
        Image(systemName: symbol)
            .frame(width: 28, height: 28)
            .contentShape(Rectangle())
    }

    private var careerChips: some View {
        ScrollView(.horizontal, showsIndicators: false) {
            HStack(spacing: 8) {
                chip(l10n("share.career.overview"), tint: nil, selected: model.careerSource == nil) { model.select(careerSource: nil) }
                ForEach(model.careerAgents, id: \.self) { source in
                    chip(l10n(source.titleKey), tint: source.tint, selected: model.careerSource == source) {
                        model.select(careerSource: source)
                    }
                }
            }
            .padding(.horizontal, 24)
        }
    }

    private func chip(_ title: String, tint: RGBColor?, selected: Bool, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            HStack(spacing: 6) {
                if let tint { Circle().fill(tint.color).frame(width: 7, height: 7) }
                Text(title).font(.system(size: 12, weight: selected ? .semibold : .regular)).lineLimit(1)
            }
            .padding(.horizontal, 11)
            .padding(.vertical, 5)
            .background(Capsule().fill(selected ? Color.accentColor.opacity(0.18) : Color.primary.opacity(0.05)))
            .overlay(Capsule().strokeBorder(selected ? Color.accentColor.opacity(0.55) : Color.primary.opacity(0.08), lineWidth: 1))
            .contentShape(Capsule())
        }
        .buttonStyle(.plain)
        .accessibilityAddTraits(selected ? .isSelected : [])
    }

    private var preview: some View {
        GeometryReader { proxy in
            let size = ShareCardView.size
            let scale = min(proxy.size.width / size.width, proxy.size.height / size.height, 1.25)
            ZStack {
                ShareCardView(content: model.content, character: model.art, icon: ShareExport.appIcon)
                    .frame(width: size.width, height: size.height)
                    .clipShape(RoundedRectangle(cornerRadius: 14, style: .continuous))
                    // A picture, not a control: clipping hides its glows but leaves them hit-testable, and scaled up
                    // they reached over the kind picker and the arrows and swallowed their clicks.
                    .allowsHitTesting(false)
                    .scaleEffect(scale)
                    .frame(width: size.width * scale, height: size.height * scale)
                    .shadow(color: .black.opacity(0.35), radius: 24, y: 12)
                    .animation(motion, value: model.content)
                    .accessibilityElement(children: .ignore)
                    .accessibilityLabel(l10n("share.a11y.card", model.content.kind))
                    .accessibilityValue(spokenSummary)
                overlay
                    .frame(width: size.width * scale, height: size.height * scale, alignment: .bottom)
            }
            .frame(width: proxy.size.width, height: proxy.size.height)
        }
    }

    @ViewBuilder private var overlay: some View {
        VStack {
            Spacer()
            if case .downloading(let name, let progress) = model.character {
                HStack(spacing: 8) {
                    ProgressView(value: max(progress, 0.02)).progressViewStyle(.circular).controlSize(.small)
                    Text(l10n("share.character.loading", name)).font(.system(size: 12, weight: .medium))
                }
                .padding(.horizontal, 14)
                .padding(.vertical, 8)
                .background(.regularMaterial, in: Capsule())
                .transition(.opacity)
            } else if let notice = model.notice {
                Label(notice, systemImage: "checkmark.circle.fill")
                    .font(.system(size: 12.5, weight: .medium))
                    .padding(.horizontal, 14)
                    .padding(.vertical, 8)
                    .background(.regularMaterial, in: Capsule())
                    .transition(.move(edge: .bottom).combined(with: .opacity))
            }
        }
        .padding(.bottom, 18)
        .animation(motion, value: model.notice)
        .animation(motion, value: model.character)
    }

    private var actions: some View {
        HStack(spacing: 10) {
            Button { model.reroll() } label: { Label(l10n("share.action.reroll"), systemImage: "dice") }
                .keyboardShortcut("r", modifiers: .command)
                .disabled(model.report.isEmpty)
            Toggle(l10n("share.showCost"), isOn: Binding(get: { model.showsCost }, set: { model.setShowsCost($0) }))
                .toggleStyle(.checkbox)
                .padding(.leading, 6)
            Spacer(minLength: 12)
            Button(l10n("share.action.save")) { model.save(from: shareAnchor?.window) }
                .keyboardShortcut("s", modifiers: .command)
                .disabled(!model.canExport)
            Button(l10n("share.action.share")) { if let shareAnchor { model.share(from: shareAnchor) } }
                .background(ViewAnchor(view: $shareAnchor))
                .disabled(!model.canExport)
            Button { model.copy() } label: { Label(l10n("share.action.copy"), systemImage: "doc.on.doc") }
                .keyboardShortcut("c", modifiers: .command)
                .buttonStyle(.borderedProminent)
                .disabled(!model.canExport)
        }
        .controlSize(.large)
    }

    /// What the card says, for VoiceOver.
    private var spokenSummary: String {
        let content = model.content
        var parts = [content.range]
        if !content.isEmpty {
            parts.append(content.heroEyebrow + " " + content.hero.number + content.hero.unit)
            if let cost = content.cost { parts.append(cost) }
            if let champion = content.champion {
                parts.append([champion.eyebrow, champion.name, champion.title?.title, champion.title?.motto].compactMap { $0 }.joined(separator: " "))
            }
            parts += content.rows.map { "\($0.name) \($0.value)" }
            parts += content.stats.map { "\($0.label) \($0.value)" }
        } else {
            parts.append(content.emptyText)
        }
        return parts.joined(separator: "，")
    }
}

/// The window's quiet stage: a soft vignette that lets the dark card stand out in either appearance.
private struct StudioBackdrop: View {
    @Environment(\.colorScheme) private var scheme

    var body: some View {
        ZStack {
            Color(nsColor: .windowBackgroundColor)
            RadialGradient(colors: [Color.primary.opacity(scheme == .dark ? 0.05 : 0.0), Color.primary.opacity(scheme == .dark ? 0 : 0.06)],
                           center: .center, startRadius: 120, endRadius: 620)
        }
        .ignoresSafeArea()
    }
}

/// Hands out the AppKit view behind a SwiftUI control, for anchoring the share menu.
private struct ViewAnchor: NSViewRepresentable {
    @Binding var view: NSView?

    func makeNSView(context: Context) -> NSView {
        let anchor = NSView()
        DispatchQueue.main.async { view = anchor }
        return anchor
    }

    func updateNSView(_ nsView: NSView, context: Context) {}
}
