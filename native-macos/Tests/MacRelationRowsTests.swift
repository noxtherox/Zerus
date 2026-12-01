import XCTest
@testable import Zerus_Native

final class MacRelationRowsTests: XCTestCase {
    func testNewestCreatedFirstWithUnresolvedLinksLast() {
        func note(_ name: String, created: Date?, modified: Date) -> NoteDocument {
            var doc = NoteDocument(path: "Work/\(name).md", content: "# \(name)\n", modified: modified)
            doc.created = created
            return doc
        }
        let old = note("Old", created: Date(timeIntervalSince1970: 100), modified: Date(timeIntervalSince1970: 900))
        let new = note("New", created: Date(timeIntervalSince1970: 500), modified: Date(timeIntervalSince1970: 500))
        let fallback = note("Fallback", created: nil, modified: Date(timeIntervalSince1970: 300))
        let rows: [MacRelationRows.Row] = [
            .init(offset: 0, text: "Missing", reference: nil, target: nil),
            .init(offset: 1, text: "Old", reference: nil, target: old),
            .init(offset: 2, text: "Fallback", reference: nil, target: fallback),
            .init(offset: 3, text: "New", reference: nil, target: new),
        ]
        XCTAssertEqual(MacRelationRows.newestFirst(rows).map(\.text), ["New", "Fallback", "Old", "Missing"])
    }
}
