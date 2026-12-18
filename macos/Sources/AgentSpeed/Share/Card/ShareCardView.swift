import SwiftUI

/// The share card (SHARE 6): 540 × 675 pt, drawn at 2× into a 1080 × 1350 image (4:5, what feeds and chats show
/// uncropped). Dark smoked glass; the character's color lights it from behind her.
struct ShareCardView: View {
    static let size = CGSize(width: 540, height: 675)
    static let inset: CGFloat = 18
    static let margin: CGFloat = 44
    static let columnWidth: CGFloat = 236

    let content: ShareCardContent
    let character: ShareCharacterArt?
    /// The app icon for the footer.
    let icon: CGImage?

    private var accent: RGBColor { character?.accent ?? content.tint }

    var body: some View {
        ZStack(alignment: .topLeading) {
            ShareCardBackdrop(accent: accent.color, tint: (content.champion?.tint ?? accent).color, hasCharacter: character != nil)
            ShareCardPanel()
            if let character {
                ShareCardFigure(art: character)
            }
            column
                .padding(.leading, Self.margin)
                .padding(.top, 40)
                .frame(width: Self.margin + Self.columnWidth, alignment: .leading)
            ShareCardFooter(content: content, icon: icon, caption: character?.name)
        }
        .frame(width: Self.size.width, height: Self.size.height)
        .environment(\.colorScheme, .dark)
    }

    private var column: some View {
        VStack(alignment: .leading, spacing: 0) {
            ShareCardHeader(kind: content.kind, range: content.range, accent: accent)
                .fixedSize()
            if content.isEmpty {
                Text(content.emptyText)
                    .font(.system(size: 26, weight: .semibold))
                    .foregroundStyle(ShareInk.primary)
                    .padding(.top, 150)
            } else {
                // A two-line title and motto leave room for fewer rows; nothing is ever squeezed smaller.
                ViewThatFits(in: .vertical) {
                    blocks(rows: content.rowSets[0])
                    blocks(rows: content.rowSets[1])
                    blocks(rows: content.rowSets[2])
                }
            }
        }
        .frame(height: Self.size.height - 40, alignment: .top)
    }

    private func blocks(rows: [ShareCardContent.Row]) -> some View {
        VStack(alignment: .leading, spacing: 0) {
            ShareCardHero(content: content, accent: accent)
                .padding(.top, 22)
            // Slack is shared out between the blocks, so a card with one row breathes evenly instead of leaving a
            // hole in the middle.
            Spacer(minLength: 18)
            if let champion = content.champion {
                ShareCardChampion(champion: champion, accent: accent)
            }
            Spacer(minLength: 14)
            ShareCardRows(title: content.rowsTitle, rows: rows)
            Spacer(minLength: 14)
            ShareCardStats(stats: content.stats)
                .padding(.bottom, 76)
        }
    }
}

/// Text colors on the card: contrast ≥ 4.5:1 on the darkest and the brightest part of the backdrop.
enum ShareInk {
    static let primary = Color(white: 0.965)
    static let secondary = Color(white: 0.965).opacity(0.66)
    static let tertiary = Color(white: 0.965).opacity(0.5)
    static let hairline = Color.white.opacity(0.09)
}
