import XCTest
@testable import Zerus_Native

final class MacInspectorPolishTests: XCTestCase {
    func testRemovingAttachmentDropsEveryLinkAndOnlyBlankLines() {
        let source = """
        Intro with [the sheet](assets/a.xlsx) inline.

        ![shot](assets/shot%201.png)

        [![thumb](assets/shot%201.png)](assets/shot%201.png)

        <img src="assets/shot%201.png" width="200">

        Keep ![other](assets/other.png) and `![code](assets/shot%201.png)`.

        """
        let result = MacAttachmentText.removing("assets/shot%201.png", from: source)
        XCTAssertEqual(result, """
        Intro with [the sheet](assets/a.xlsx) inline.

        Keep ![other](assets/other.png) and `![code](assets/shot%201.png)`.

        """)
        XCTAssertEqual(MacAttachmentText.removing("assets/a.xlsx", from: "Intro with [the sheet](assets/a.xlsx \"Title (v2)\") inline.\n"), "Intro with  inline.\n")
        XCTAssertEqual(MacAttachmentText.removing("assets/missing.png", from: source), source)
    }

    func testVersionTimelineMergesNewestFirstAndKeepsCurrentRevision() {
        func revision(_ number: Int, _ at: String, deleted: Bool = false) -> NativeNoteRevision {
            .init(id: "r\(number)", number: number, createdAt: at, content: "", deletedAt: deleted ? at : nil)
        }
        func snapshot(_ id: String, _ at: String, label: String? = nil) -> NativeHistoryVersion {
            .init(path: id, bytes: Data(), id: id, parentID: nil, timestamp: at, source: "mac", kept: false, label: label, checkpoint: false, depth: 0, hash: id)
        }
        let revisions = [revision(1, "2026-12-01T10:00:00.000Z"), revision(2, "2026-12-09T11:21:00.000Z"), revision(3, "2026-12-10T08:00:00.000Z", deleted: true)]
        let snapshots = (10...15).map { snapshot("s\($0)", "2026-12-\($0)T09:00:00.000Z") } + [snapshot("labelled", "2026-11-18T14:12:00.000Z", label: "Status changed")]
        let entries = MacVersionTimeline.entries(revisions: revisions, currentID: "r2", snapshots: snapshots)
        XCTAssertEqual(entries.map(\.id), ["s15", "s14", "s13", "r2"], "The current revision replaces the oldest row when newer snapshots fill the list")
        XCTAssertEqual(entries.last?.title, "Revision 2")
        XCTAssertTrue(entries.last?.current == true)
        XCTAssertEqual(MacVersionTimeline.entries(revisions: [], currentID: nil, snapshots: [snapshots.last!]).first?.title, "Status changed")
        XCTAssertTrue(MacVersionTimeline.entries(revisions: [], currentID: nil, snapshots: []).isEmpty)
    }

    func testVersionDatesStayShort() {
        // Formatting uses the current time zone, so build the calendar from it.
        let calendar = Calendar.current
        let now = calendar.date(from: DateComponents(year: 2026, month: 12, day: 14, hour: 15))!
        let today = calendar.date(byAdding: .hour, value: -2, to: now)!
        XCTAssertEqual(MacVersionTimeline.dateText(today, now: now, calendar: calendar), today.formatted(date: .omitted, time: .shortened))
        XCTAssertEqual(MacVersionTimeline.dateText(calendar.date(byAdding: .day, value: -1, to: now)!, now: now, calendar: calendar), "Yesterday")
        let older = calendar.date(byAdding: .day, value: -5, to: now)!
        XCTAssertEqual(MacVersionTimeline.dateText(older, now: now, calendar: calendar), older.formatted(.dateTime.day().month(.abbreviated)))
        let lastYear = calendar.date(byAdding: .year, value: -1, to: now)!
        XCTAssertEqual(MacVersionTimeline.dateText(lastYear, now: now, calendar: calendar), lastYear.formatted(.dateTime.day().month(.abbreviated).year()))
    }

    func testVersionHistoryTitle() {
        XCTAssertEqual(MacPaneSection.revisions.title, "Version history")
        XCTAssertEqual(MacPaneSection.attachments.title, "Attachments")
    }
}
