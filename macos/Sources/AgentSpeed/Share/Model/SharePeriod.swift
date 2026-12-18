import Foundation

/// The cards the share window makes (SHARE 1): one calendar period, or the whole career.
enum ShareKind: String, CaseIterable, Identifiable, Sendable {
    case day, week, month, year, career

    var id: String { rawValue }
    var titleKey: String { "share.kind.\(rawValue)" }
}

/// A period a card covers. `offset` 0 is the period holding today, -1 the one before it, and so on.
struct SharePeriod: Hashable, Sendable {
    let kind: ShareKind
    let offset: Int
    /// The whole period; it may run past today while it is still going.
    let range: DayRange

    /// The days that can hold usage: the range up to today.
    func counted(today: DayKey) -> DayRange? {
        guard range.start <= today else { return nil }
        return DayRange(range.start, min(range.end, today))
    }

    var isCurrent: Bool { offset == 0 }
}

enum SharePeriods {
    /// The period of `kind` that lies `offset` periods from the one holding `today`. Weeks start on `firstWeekday`
    /// (1 = Sunday, as `Calendar` numbers them). A career runs from the first day with usage to today.
    static func period(_ kind: ShareKind, offset: Int, today: DayKey, firstWeekday: Int, firstDay: DayKey?) -> SharePeriod {
        let offset = min(offset, 0)
        switch kind {
        case .day:
            return SharePeriod(kind: kind, offset: offset, range: .single(today.adding(days: offset)))
        case .week:
            let back = (today.weekday - firstWeekday + 7) % 7
            let start = today.adding(days: -back + 7 * offset)
            return SharePeriod(kind: kind, offset: offset, range: DayRange(start, start.adding(days: 6)))
        case .month:
            let total = today.year * 12 + (today.month - 1) + offset
            let year = Int((Double(total) / 12).rounded(.down))
            let month = total - year * 12 + 1
            let start = DayKey(year: year, month: month, day: 1) ?? today
            let end = DayKey(year: year, month: month, day: DayKey.daysIn(month: month, year: year)) ?? today
            return SharePeriod(kind: kind, offset: offset, range: DayRange(start, end))
        case .year:
            let year = today.year + offset
            let start = DayKey(year: year, month: 1, day: 1) ?? today
            let end = DayKey(year: year, month: 12, day: 31) ?? today
            return SharePeriod(kind: kind, offset: offset, range: DayRange(start, end))
        case .career:
            return SharePeriod(kind: kind, offset: 0, range: DayRange(min(firstDay ?? today, today), today))
        }
    }

    /// Whether a period before `period` can still hold usage.
    static func hasEarlier(_ period: SharePeriod, firstDay: DayKey?) -> Bool {
        guard period.kind != .career, let firstDay else { return false }
        return period.range.start > firstDay
    }
}
