import SwiftUI

/// Night backdrop: deep ink, the character's color glowing behind her, a faint 270° LED sweep (the orb's dial) and
/// fine grain, which also keeps the gradients from banding once a chat app recompresses the image.
struct ShareCardBackdrop: View {
    let accent: Color
    let tint: Color
    let hasCharacter: Bool

    static let figureCenter = CGPoint(x: 400, y: 300)

    var body: some View {
        ZStack {
            LinearGradient(colors: [Color(red: 0.055, green: 0.06, blue: 0.09), Color(red: 0.024, green: 0.027, blue: 0.043)],
                           startPoint: .top, endPoint: .bottom)
            glow(tint, opacity: 0.2, diameter: 520, at: CGPoint(x: 30, y: 10))
            glow(accent, opacity: hasCharacter ? 0.5 : 0.36, diameter: 640, at: Self.figureCenter)
            glow(accent, opacity: 0.32, diameter: 300, at: CGPoint(x: 400, y: 600), squash: 0.16)
            ShareDial(accent: accent)
                .frame(width: 300, height: 300)
                .position(x: Self.figureCenter.x + 10, y: 262)
            ShareGrain()
        }
        .frame(width: ShareCardView.size.width, height: ShareCardView.size.height)
        .clipped()
    }

    private func glow(_ color: Color, opacity: Double, diameter: CGFloat, at center: CGPoint, squash: CGFloat = 1) -> some View {
        Circle()
            .fill(RadialGradient(colors: [color.opacity(opacity), color.opacity(opacity * 0.35), color.opacity(0)],
                                 center: .center, startRadius: 0, endRadius: diameter / 2))
            .frame(width: diameter, height: diameter)
            .scaleEffect(x: 1, y: squash)
            .position(center)
    }
}

/// 36 ticks on a 270° sweep, lit from faint to bright in the accent, like the orb's LED gauge at speed.
struct ShareDial: View {
    let accent: Color

    var body: some View {
        Canvas { context, size in
            let center = CGPoint(x: size.width / 2, y: size.height / 2)
            let radius = min(size.width, size.height) / 2
            let count = 36
            for index in 0..<count {
                let progress = Double(index) / Double(count - 1)
                let angle = Angle.degrees(135 + 270 * progress).radians
                let outer = CGPoint(x: center.x + cos(angle) * radius, y: center.y + sin(angle) * radius)
                let inner = CGPoint(x: center.x + cos(angle) * (radius - 13), y: center.y + sin(angle) * (radius - 13))
                var path = Path()
                path.move(to: inner)
                path.addLine(to: outer)
                let lit = progress < 0.8
                let color = lit ? accent.opacity(0.08 + 0.42 * progress) : Color.white.opacity(0.06)
                context.stroke(path, with: .color(color), style: StrokeStyle(lineWidth: 3.2, lineCap: .round))
            }
            let ring = Path(ellipseIn: CGRect(x: center.x - radius + 24, y: center.y - radius + 24,
                                              width: (radius - 24) * 2, height: (radius - 24) * 2))
            context.stroke(ring, with: .color(.white.opacity(0.035)), lineWidth: 1)
        }
    }
}

/// Fine film grain from a fixed seed, so every export of the same card is identical.
struct ShareGrain: View {
    var body: some View {
        Canvas { context, size in
            var state: UInt64 = 0x9E37_79B9_7F4A_7C15
            func next() -> Double {
                state = state &* 6_364_136_223_846_793_005 &+ 1_442_695_040_888_963_407
                return Double(state >> 11) / Double(1 << 53)
            }
            for _ in 0..<5200 {
                let point = CGRect(x: next() * size.width, y: next() * size.height, width: 0.7, height: 0.7)
                context.fill(Path(ellipseIn: point), with: .color(.white.opacity(0.018 + next() * 0.035)))
            }
        }
        .allowsHitTesting(false)
    }
}

/// The glass sheet the content sits on.
struct ShareCardPanel: View {
    var body: some View {
        RoundedRectangle(cornerRadius: 28, style: .continuous)
            .fill(LinearGradient(colors: [.white.opacity(0.05), .white.opacity(0.012), .white.opacity(0.03)],
                                 startPoint: .topLeading, endPoint: .bottomTrailing))
            .overlay(
                RoundedRectangle(cornerRadius: 28, style: .continuous)
                    .strokeBorder(LinearGradient(colors: [.white.opacity(0.2), .white.opacity(0.04), .white.opacity(0.1)],
                                                 startPoint: .topLeading, endPoint: .bottomTrailing), lineWidth: 1)
            )
            .padding(ShareCardView.inset)
    }
}

/// The character, standing on the card's floor at the right.
struct ShareCardFigure: View {
    let art: ShareCharacterArt

    static let floor: CGFloat = 590
    static let maxHeight: CGFloat = 452
    static let maxWidth: CGFloat = 220
    static let rightEdge: CGFloat = 514

    var body: some View {
        let aspect = CGFloat(art.image.width) / CGFloat(max(art.image.height, 1))
        let height = min(Self.maxHeight, Self.maxWidth / max(aspect, 0.01))
        let width = height * aspect
        let centerX = min(ShareCardBackdrop.figureCenter.x, Self.rightEdge - width / 2)
        Image(decorative: art.image, scale: 1)
            .resizable()
            .interpolation(.high)
            .antialiased(true)
            .frame(width: width, height: height)
            .shadow(color: .black.opacity(0.45), radius: 18, x: 0, y: 10)
            .position(x: centerX, y: Self.floor - height / 2)
    }
}

struct ShareCardHeader: View {
    let kind: String
    let range: String
    let accent: RGBColor

    var body: some View {
        HStack(spacing: 10) {
            Text(kind)
                .font(.system(size: 12, weight: .bold))
                .foregroundStyle(accent.mixOKLab(.white, 0.55).color)
                .padding(.horizontal, 10)
                .padding(.vertical, 4)
                .background(Capsule().fill(accent.color.opacity(0.17)))
                .overlay(Capsule().strokeBorder(accent.color.opacity(0.4), lineWidth: 0.75))
            Text(range)
                .font(.system(size: 12, weight: .medium))
                .monospacedDigit()
                .foregroundStyle(ShareInk.secondary)
                .lineLimit(1)
                .fixedSize()
        }
    }
}

struct ShareEyebrow: View {
    let text: String

    var body: some View {
        Text(text)
            .font(.system(size: 10.5, weight: .semibold))
            .tracking(1.4)
            .foregroundStyle(ShareInk.tertiary)
            .lineLimit(1)
    }
}

struct ShareCardHero: View {
    let content: ShareCardContent
    let accent: RGBColor

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            ShareEyebrow(text: content.heroEyebrow)
            HStack(alignment: .firstTextBaseline, spacing: 5) {
                Text(content.hero.number)
                    .font(.system(size: 78, weight: .bold))
                    .tracking(-2.6)
                    .monospacedDigit()
                    .foregroundStyle(LinearGradient(colors: [.white, Color(white: 0.8)], startPoint: .top, endPoint: .bottom))
                if !content.hero.unit.isEmpty {
                    Text(content.hero.unit)
                        .font(.system(size: 28, weight: .semibold))
                        .foregroundStyle(ShareInk.secondary)
                }
            }
            .lineLimit(1)
            .minimumScaleFactor(0.55)
            .padding(.top, 2)
            Text(content.exact)
                .font(.system(size: 11.5, weight: .medium))
                .monospacedDigit()
                .foregroundStyle(ShareInk.tertiary)
                .lineLimit(1)
                .minimumScaleFactor(0.8)
            if let cost = content.cost {
                Text(cost)
                    .font(.system(size: 14.5, weight: .semibold))
                    .monospacedDigit()
                    .foregroundStyle(accent.mixOKLab(.white, 0.6).color)
                    .lineLimit(1)
                    .minimumScaleFactor(0.8)
                    .padding(.top, 10)
            }
        }
    }
}

struct ShareCardChampion: View {
    let champion: ShareCardContent.Champion
    let accent: RGBColor

    var body: some View {
        HStack(alignment: .top, spacing: 12) {
            Capsule()
                .fill(LinearGradient(colors: [accent.color, accent.color.opacity(0.05)], startPoint: .top, endPoint: .bottom))
                .frame(width: 2.5)
            VStack(alignment: .leading, spacing: 0) {
                ShareEyebrow(text: champion.eyebrow)
                HStack(spacing: 7) {
                    Circle()
                        .fill(champion.tint.color)
                        .frame(width: 7, height: 7)
                        .shadow(color: champion.tint.color.opacity(0.8), radius: 4)
                    Text(champion.name)
                        .font(.system(size: 14.5, weight: .semibold))
                        .foregroundStyle(ShareInk.primary)
                        .lineLimit(1)
                }
                .padding(.top, 7)
                if let title = champion.title {
                    Text(title.title)
                        .font(.system(size: 24, weight: .heavy))
                        .tracking(0.2)
                        .foregroundStyle(LinearGradient(colors: [accent.mixOKLab(.white, 0.35).color, .white],
                                                        startPoint: .leading, endPoint: .trailing))
                        .lineLimit(2)
                        .minimumScaleFactor(0.7)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(.top, 8)
                    Text(title.motto)
                        .font(.system(size: 12.5, weight: .regular))
                        .foregroundStyle(ShareInk.secondary)
                        .lineSpacing(2)
                        .lineLimit(2)
                        .fixedSize(horizontal: false, vertical: true)
                        .padding(.top, 6)
                }
            }
        }
        .fixedSize(horizontal: false, vertical: true)
    }
}

struct ShareCardRows: View {
    static let barWidth: CGFloat = ShareCardView.columnWidth - 78

    let title: String
    let rows: [ShareCardContent.Row]

    private var hasDetail: Bool { rows.contains { $0.detail != nil } }

    var body: some View {
        VStack(alignment: .leading, spacing: 0) {
            ShareEyebrow(text: title)
            ForEach(rows) { row in
                VStack(spacing: 5) {
                    HStack(spacing: 7) {
                        Circle().fill(row.tint.color).frame(width: 6, height: 6)
                        Text(row.name)
                            .font(.system(size: 12.5, weight: .medium))
                            .foregroundStyle(ShareInk.primary)
                            .lineLimit(1)
                            .truncationMode(.middle)
                        Spacer(minLength: 8)
                        Text(row.value)
                            .font(.system(size: 12.5, weight: .semibold))
                            .monospacedDigit()
                            .foregroundStyle(ShareInk.primary)
                            .lineLimit(1)
                            .fixedSize()
                    }
                    // Bars share one length so they compare at a glance; the amount takes the space after them.
                    HStack(spacing: 0) {
                        let width = hasDetail ? Self.barWidth : ShareCardView.columnWidth
                        ZStack(alignment: .leading) {
                            Capsule().fill(Color.white.opacity(0.07))
                            Capsule()
                                .fill(LinearGradient(colors: [row.tint.color, row.tint.color.opacity(0.55)],
                                                     startPoint: .leading, endPoint: .trailing))
                                .frame(width: max(3, width * row.fraction))
                        }
                        .frame(width: width, height: 3)
                        if let detail = row.detail {
                            Text(detail)
                                .font(.system(size: 10, weight: .medium))
                                .monospacedDigit()
                                .foregroundStyle(ShareInk.tertiary)
                                .lineLimit(1)
                                .minimumScaleFactor(0.8)
                                .frame(maxWidth: .infinity, alignment: .trailing)
                        }
                    }
                    .frame(height: 12)
                }
                .padding(.top, 8)
            }
        }
    }
}

struct ShareCardStats: View {
    let stats: [ShareCardContent.Stat]

    var body: some View {
        HStack(alignment: .top, spacing: 0) {
            ForEach(Array(stats.enumerated()), id: \.element.id) { index, stat in
                if index > 0 {
                    Rectangle().fill(ShareInk.hairline).frame(width: 1, height: 30).padding(.horizontal, 12)
                }
                VStack(alignment: .leading, spacing: 3) {
                    Text(stat.value)
                        .font(.system(size: 15.5, weight: .semibold))
                        .monospacedDigit()
                        .foregroundStyle(ShareInk.primary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.7)
                    Text(stat.label)
                        .font(.system(size: 10, weight: .medium))
                        .foregroundStyle(ShareInk.tertiary)
                        .lineLimit(1)
                        .minimumScaleFactor(0.8)
                }
                .fixedSize(horizontal: true, vertical: false)
            }
        }
    }
}

/// The provenance line: where the numbers come from, in the quiet voice of a photo credit.
struct ShareCardFooter: View {
    let content: ShareCardContent
    let icon: CGImage?
    let caption: String?

    var body: some View {
        VStack(spacing: 0) {
            Spacer(minLength: 0)
            if let caption {
                Text(caption)
                    .font(.system(size: 8.5, weight: .medium))
                    .foregroundStyle(ShareInk.tertiary.opacity(0.85))
                    .lineLimit(1)
                    .minimumScaleFactor(0.7)
                    .frame(maxWidth: .infinity, alignment: .trailing)
                    .padding(.bottom, 9)
            }
            Rectangle().fill(ShareInk.hairline).frame(height: 1)
            HStack(spacing: 8) {
                if let icon {
                    Image(decorative: icon, scale: 1)
                        .resizable()
                        .interpolation(.high)
                        .frame(width: 17, height: 17)
                }
                Text(content.footer)
                    .font(.system(size: 10.5, weight: .medium))
                    .foregroundStyle(ShareInk.secondary)
                    .lineLimit(1)
                Spacer(minLength: 12)
                Text(content.address)
                    .font(.system(size: 10.5, weight: .medium, design: .monospaced))
                    .foregroundStyle(ShareInk.secondary)
                    .lineLimit(1)
                    .fixedSize()
            }
            .padding(.top, 13)
        }
        .padding(.horizontal, ShareCardView.margin)
        .padding(.bottom, 34)
        .frame(width: ShareCardView.size.width, height: ShareCardView.size.height)
    }
}
