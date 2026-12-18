import Foundation

/// An honorary title and the motto that goes with it (SHARE 3).
struct ShareTitle: Equatable, Sendable {
    let title: String
    let motto: String
}

/// The title pools of `spec/assets/share-titles.json`, one per language, embedded in `ShareTitlesJSON`.
struct ShareTitlePool: Sendable {
    static let format = "agent-speed-share-titles"

    let titles: [AppLanguage: [ShareTitle]]

    static let bundled: ShareTitlePool = (try? ShareTitlePool(json: Data(ShareTitlesJSON.text.utf8))) ?? ShareTitlePool(titles: [:])

    init(titles: [AppLanguage: [ShareTitle]]) {
        self.titles = titles
    }

    init(json: Data) throws {
        struct File: Decodable {
            let format: String
            let version: Int
            let titles: [String: [[String]]]
        }
        let file = try JSONDecoder().decode(File.self, from: json)
        guard file.format == Self.format, file.version == 1 else { throw CocoaError(.fileReadCorruptFile) }
        var titles: [AppLanguage: [ShareTitle]] = [:]
        for (key, pairs) in file.titles {
            guard let language = AppLanguage(rawValue: key) else { continue }
            titles[language] = pairs.compactMap { pair in
                pair.count == 2 && !pair[0].isEmpty && !pair[1].isEmpty ? ShareTitle(title: pair[0], motto: pair[1]) : nil
            }
        }
        self.titles = titles
    }

    func pool(_ language: AppLanguage) -> [ShareTitle] {
        if let pool = titles[language], !pool.isEmpty { return pool }
        return titles[.en] ?? []
    }
}

/// Draws titles at random without repeating a recent one (SHARE 3): the last draws of each language are kept per
/// user, up to half the pool, so a title comes back only after most of the others have shown.
@MainActor
final class ShareTitleDeck {
    static let storageKey = "shareRecentTitles"

    private let pool: ShareTitlePool
    private let storage: UserDefaults
    private var generator: any RandomNumberGenerator

    init(pool: ShareTitlePool = .bundled, storage: UserDefaults, generator: any RandomNumberGenerator = SystemRandomNumberGenerator()) {
        self.pool = pool
        self.storage = storage
        self.generator = generator
    }

    func draw(_ language: AppLanguage) -> ShareTitle? {
        let titles = pool.pool(language)
        guard !titles.isEmpty else { return nil }
        let key = "\(Self.storageKey).\(language.rawValue)"
        var recent = (storage.array(forKey: key) as? [Int])?.filter { titles.indices.contains($0) } ?? []
        let memory = titles.count / 2
        let blocked = Set(recent.suffix(memory))
        let open = titles.indices.filter { !blocked.contains($0) }
        let index = open.randomElement(using: &generator) ?? titles.indices.randomElement(using: &generator)!
        recent.append(index)
        storage.set(Array(recent.suffix(max(memory, 1))), forKey: key)
        return titles[index]
    }
}
