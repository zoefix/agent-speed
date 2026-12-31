import AgentSpeedOrbModel
import AppKit

/// The board window's content: the board and, above it, the canvas of its effects, which reaches `margin` past the
/// board on every side (sparks, waves and the bloom leave it). One window holds both, so the effects are never on screen
/// without their board, on another Space, or above a window that covers it. Only the board takes the pointer.
final class BoardStageView: NSView {
    static let margin = CGFloat(BoardEffects.margin)

    private let board: NSView
    private let effects: NSView

    init(board: NSView, effects: NSView) {
        self.board = board
        self.effects = effects
        super.init(frame: .zero)
        wantsLayer = true
        addSubview(board)
        addSubview(effects)
    }

    @available(*, unavailable)
    required init?(coder: NSCoder) {
        fatalError("init(coder:) is not supported")
    }

    override var isOpaque: Bool { false }
    override var mouseDownCanMoveWindow: Bool { false }

    override func hitTest(_ point: NSPoint) -> NSView? {
        let hit = super.hitTest(point)
        return hit === self ? nil : hit
    }

    override func setFrameSize(_ newSize: NSSize) {
        super.setFrameSize(newSize)
        guard min(newSize.width, newSize.height) > 2 * Self.margin else { return }
        board.frame = bounds.insetBy(dx: Self.margin, dy: Self.margin)
        effects.frame = bounds
    }
}
