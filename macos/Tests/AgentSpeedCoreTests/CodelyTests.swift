import Foundation
import Testing
@testable import AgentSpeedCore

@Suite("Codely CLI")
struct CodelyTests {
    @Test func theChildKnowsItsModelBeforeTheFirstResponse() throws {
        let child = Fixtures.root.appendingPathComponent("codely/tmp/project/chats/child.jsonl")
        let data = try Data(contentsOf: child)
        var parser = TranscriptParser(family: .codely, agentId: child.path, fileID: 1)
        var deduper = Deduper()
        var lines = 0
        var responses: [ResponseUpsert] = []
        forEachLine(in: data) { line in
            lines += 1
            guard lines <= 3 else { return }
            parser.consume(rawLine: line, deduper: &deduper) { responses.append($0) }
        }
        #expect(parser.state.isSubagent && parser.state.phase == .generating)
        #expect(parser.state.model == "codely-core")
        #expect(responses.isEmpty)
    }

    @Test func journalUpsertsCallsAndLinksItsChild() throws {
        let chats = Fixtures.root.appendingPathComponent("codely/tmp/project/chats")
        let main = chats.appendingPathComponent("root.jsonl")
        let child = chats.appendingPathComponent("child.jsonl")
        var deduper = Deduper()
        var parentParser = TranscriptParser(family: .codely, agentId: main.path, fileID: 1)
        var childParser = TranscriptParser(family: .codely, agentId: child.path, fileID: 2)

        func read(_ path: URL, with parser: inout TranscriptParser) throws -> [ResponseUpsert] {
            var responses: [ResponseUpsert] = []
            let data = try Data(contentsOf: path)
            forEachLine(in: data) { line in
                parser.consume(rawLine: line, deduper: &deduper, emit: { responses.append($0) })
            }
            return responses
        }

        let responses = try read(main, with: &parentParser)
        #expect(responses.map(\.record.key) == ["codely:call", "codely:call", "codely:answer"])
        #expect(responses.map(\.isCompletion) == [true, false, true])
        #expect(responses.map(\.record.source) == [.codely, .codely, .codely])
        #expect(responses.map { $0.record.usage.input } == [105, 115, 120])
        #expect(responses.map { $0.record.usage.output } == [53, 53, 10])
        #expect(responses.allSatisfy { $0.record.startMs == $0.record.endMs - 2000 && $0.record.firstMs == nil })
        #expect(parentParser.state.phase == .idle)
        #expect(parentParser.state.malformedLines == 0)
        #expect(try read(child, with: &childParser).map(\.record.key) == ["codely:child-answer"])
        #expect(childParser.state.isSubagent)
        let links = AgentParents.resolve([
            .init(id: main.path, family: .codely, thread: parentParser.state.thread),
            .init(id: child.path, family: .codely, thread: childParser.state.thread),
        ])
        #expect(links[child.path] == main.path)

        let root = chats.deletingLastPathComponent().deletingLastPathComponent().path
        var index = DirectoryIndex(root: root, names: .codelySession)
        #expect(Set(index.scan()) == Set([main.path, child.path]))
    }
}
