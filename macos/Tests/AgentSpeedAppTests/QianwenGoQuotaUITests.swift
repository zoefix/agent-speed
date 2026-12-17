import AgentSpeedCore
import Foundation
import Testing
@testable import AgentSpeed

/// Qianwen Go's points and limits (QUOTAS 9.11; DESIGN 4 *Points*, 5 *額度*, 10): the switch, the Settings status line,
/// the dashboard's first line, the menu bar's words, the card's 24-hour rule, and a live round over a cache written
/// here. Synthetic data only; the user's own cache is never read.
@Suite("Qianwen Go quota")
@MainActor
struct QianwenGoQuotaUITests {
    static let now: Int64 = 1_794_338_773_000

    static func model() -> AppModel {
        let suite = "QianwenGoQuotaUITests.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defaults.removePersistentDomain(forName: suite)
        let model = AppModel(settings: AppSettings(defaults: defaults))
        model.settings.language = .zhHant
        model.l10n.apply(.zhHant)
        return model
    }

    static func snapshot(points: Int64? = 12345, observedAgoMinutes: Int64 = 7) -> QuotaSnapshot {
        QuotaSnapshot(source: .qianwenGo, observedMs: now - observedAgoMinutes * 60_000, windows: [
            QuotaWindow(kind: .fiveHour, usedPercent: 0, resetsAtMs: nil),
            QuotaWindow(kind: .sevenDay, usedPercent: 34, resetsAtMs: now + 2 * 86_400_000),
        ], availablePoints: points)
    }

    @Test func theSwitchStartsOnPersistsAndNeedsTheSource() {
        let suite = "QianwenGoQuotaUITests.defaults.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suite)!
        defaults.removePersistentDomain(forName: suite)
        let settings = AppSettings(defaults: defaults)
        #expect(settings.quotaQianwenGo && settings.showsQuota(.qianwenGo))
        settings.quotaQianwenGo = false
        #expect(defaults.object(forKey: "quotaQianwenGo") as? Bool == false)
        #expect(!AppSettings(defaults: defaults).quotaQianwenGo)
        settings.quotaQianwenGo = true
        settings.setEnabled(.qianwenGo, false)
        #expect(settings.quotaSwitch(.qianwenGo) && !settings.showsQuota(.qianwenGo))
        #expect(QuotaController.sources.contains(.qianwenGo) && !QuotaController.estimatedSources.contains(.qianwenGo))
    }

    @Test func theStatusLineSaysThePointsAndWhenTheCacheWasWritten() {
        let zh = Localizer(preference: .zhHant), en = Localizer(preference: .en)
        let time = AppModel.quotaTime(Self.now - 7 * 60_000, nowMs: Self.now, locale: en.locale)
        #expect(QianwenGoQuotaRow.status(Self.snapshot(), nowMs: Self.now, l10n: en) == "12,345 points left · Updated \(time)")
        #expect(QianwenGoQuotaRow.status(Self.snapshot(points: nil), nowMs: Self.now, l10n: en) == "Updated \(time)")
        #expect(QianwenGoQuotaRow.status(nil, nowMs: Self.now, l10n: zh) == "等待千問 Go! 的額度快取")
        #expect(zh.quotaPoints(1_234_567) == "可用積分 1,234,567" && en.quotaPoints(0) == "0 points left")
    }

    @Test func theDashboardPutsThePointsOnTheFirstLine() throws {
        let model = Self.model()
        model.quota.preview(desktop: nil, cli: nil, qianwen: Self.snapshot(), nowMs: Self.now)
        let lines = model.quotaLines(.qianwenGo)
        #expect(lines.map(\.label) == ["5h", "7d"] && lines.map(\.percentText) == ["0%", "34%"])
        #expect(lines[0].amount == "可用積分 12,345" && lines[0].amountCap == nil && lines[1].amount == nil)
        #expect(lines[0].tooltip.hasSuffix("\n可用積分 12,345") && !lines[1].tooltip.contains("積分"))
        #expect(lines[0].spoken.hasSuffix(model.l10n("list.separator") + "可用積分 12,345"))
        model.quota.preview(desktop: nil, cli: nil, qianwen: Self.snapshot(points: nil), nowMs: Self.now)
        #expect(model.quotaLines(.qianwenGo).allSatisfy { $0.amount == nil && $0.points == nil })
        model.settings.quotaQianwenGo = false
        #expect(model.quotaLines(.qianwenGo).isEmpty && model.quota.snapshot(.qianwenGo) == nil)
    }

    @Test func theMenuBarSaysThePointsButNeverDrawsThem() {
        let l10n = Localizer(preference: .zhHant)
        let block = StatusItemQuota(source: .qianwenGo, read: true, snapshot: Self.snapshot(), percent: .used,
                                    nowMs: Self.now, l10n: l10n)
        #expect(block.lines.map(\.number) == ["0%", "34%"])
        #expect(block.spoken.hasSuffix(l10n("list.separator") + "可用積分 12,345") && block.tooltip.contains("可用積分 12,345"))
        let without = StatusItemQuota(source: .qianwenGo, read: true, snapshot: Self.snapshot(points: nil), percent: .used,
                                      nowMs: Self.now, l10n: l10n)
        #expect(!without.spoken.contains("積分") && without.lines == block.lines)
    }

    @Test func theCardTakesTheAppOrItsAgentWithinADay() {
        let model = Self.model()
        func card(_ apps: QuotaApps, minutes: Int64) -> [SourceKind] {
            model.quota.preview(desktop: nil, cli: nil, qianwen: Self.snapshot(observedAgoMinutes: minutes), apps: apps,
                                nowMs: Self.now)
            return model.quota.cardSnapshots(within: nil).map(\.source)
        }
        #expect(card(QuotaApps(qianwenApp: true), minutes: 23 * 60) == [.qianwenGo])
        #expect(card(QuotaApps(agents: [.qianwenGo]), minutes: 7) == [.qianwenGo])
        #expect(card(QuotaApps(qianwenApp: true), minutes: 25 * 60).isEmpty, "older than a day")
        #expect(card(QuotaApps(), minutes: 7).isEmpty, "the app does not run")
        #expect(model.quota.listedSources.contains(.qianwenGo), "the dashboard lists it while it is fresh")
        #expect(QuotaApps(qianwenApp: true).running == [.qianwenGo])
    }

    @Test func aLiveRoundReadsTheCacheAndForgetsItWhenSwitchedOff() async throws {
        let folders = try QuotaControllerLiveTests.Folders()
        let account = "qwen-vip-pc-v3-detail-data-v1:ucuid:u-1:points-account"
        let json = #"{"expireAt":\#(Self.now + 600_000),"data":{"totalBalance":12345,"scopes":[{"scope":"5H","usedPercent":12,"refreshAt":\#(Self.now + 3_600_000)},{"scope":"WEEKLY","usedPercent":34,"refreshAt":\#(Self.now + 86_400_000)}]}}"#
        try Data(LevelDBLog.write(sequence: 7, key: Array("_https://p.qianwen.com".utf8) + [0, 1] + Array(account.utf8),
                                  value: [1] + Array(json.utf8)))
            .write(to: folders.url("qianwen/000003.log"))
        let settings = QuotaControllerLiveTests.settings()
        let quota = QuotaControllerLiveTests.controller(folders, settings: settings)
        quota.activate()
        defer { quota.shutdown() }
        await QuotaControllerLiveTests.waitUntil { quota.qianwen != nil }
        let snapshot = try #require(quota.qianwen)
        #expect(snapshot.source == .qianwenGo && snapshot.observedMs == Self.now && snapshot.availablePoints == 12345)
        #expect(snapshot.windows.map { $0.label() } == ["5h", "7d"])
        settings.quotaQianwenGo = false
        await QuotaControllerLiveTests.waitUntil { quota.qianwen == nil }
        #expect(quota.qianwen == nil && quota.snapshot(.qianwenGo) == nil)
    }
}

/// One LevelDB log file holding a single write batch of one value (QUOTAS 9.11, *Logs*): a full fragment with LevelDB's
/// masked CRC-32C.
enum LevelDBLog {
    static func write(sequence: UInt64, key: [UInt8], value: [UInt8]) -> [UInt8] {
        var batch = withUnsafeBytes(of: sequence.littleEndian, Array.init) + withUnsafeBytes(of: UInt32(1).littleEndian, Array.init)
        batch += [1] + varint(key.count) + key + varint(value.count) + value
        let crc = mask(crc32c([1] + batch))
        return withUnsafeBytes(of: crc.littleEndian, Array.init) + withUnsafeBytes(of: UInt16(batch.count).littleEndian, Array.init)
            + [1] + batch
    }

    private static func varint(_ value: Int) -> [UInt8] {
        var value = value, out: [UInt8] = []
        while value >= 0x80 {
            out.append(UInt8(value & 0x7F) | 0x80)
            value >>= 7
        }
        return out + [UInt8(value)]
    }

    private static func crc32c(_ bytes: [UInt8]) -> UInt32 {
        var crc: UInt32 = 0xFFFF_FFFF
        for byte in bytes {
            crc ^= UInt32(byte)
            for _ in 0..<8 { crc = crc & 1 == 1 ? (crc >> 1) ^ 0x82F6_3B78 : crc >> 1 }
        }
        return ~crc
    }

    private static func mask(_ crc: UInt32) -> UInt32 { ((crc >> 15) | (crc << 17)) &+ 0xA282_EAD8 }
}
