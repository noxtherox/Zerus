import XCTest
import SwiftUI
@testable import Zerus_Native

/// One Markdown blank line between blocks is drawn as paragraph spacing, not
/// a full empty row. Presentation only: the note's Markdown never changes.
@MainActor
final class MacBlankSeparatorTests: XCTestCase {
    /// The shape `userstory` writes: one blank line between every block.
    private let story = "# Open SDS from WireID scan\n\nEvery filler metal type has a **Safety Data Sheet (SDS)** that is renewed every three years.\n\n**WireID** already reads the item number from the filler metal barcode.\n\n# Acceptance Criteria\n\n- After scanning a filler metal barcode in **WireID**, the user can open the **SDS**.\n- The SDS shown matches the **item number** from the barcode.\n"

    override func setUp() {
        super.setUp()
        for key in [MacTypography.keys.paragraphSpacing, MacTypography.keys.lineHeight, MacTypography.keys.tightLists] { UserDefaults.standard.removeObject(forKey: key) }
        MacTypography.refresh()
    }

    // MARK: Rules

    private func blankRows(_ text: NSAttributedString) -> [Int] {
        let raw = text.string as NSString
        var rows: [Int] = [], offset = 0
        while offset < raw.length {
            let row = raw.paragraphRange(for: NSRange(location: offset, length: 0))
            if row.length == 1, raw.character(at: row.location) == 10 { rows.append(row.location) }
            offset = NSMaxRange(row)
        }
        return rows
    }

    func testEachSingleBlankLineInAStoryIsSpacing() throws {
        let rich = MacMarkdown.render(story)
        let blanks = blankRows(rich)
        XCTAssertEqual(blanks.count, 4)
        let heights = blanks.map { MacBlankSeparator.collapsedHeight(rich, row: $0) }
        XCTAssertFalse(heights.contains(nil), "\(heights)")
        let body = try XCTUnwrap(heights[0])
        XCTAssertLessThan(body, 15, "A separator must be much shorter than a text row")
        XCTAssertEqual(Set(heights), [body], "Every separator has the same height")
        XCTAssertEqual(MacMarkdown.markdown(rich), story)
    }

    func testOuterBlankLinesCollapseWhileInnerEmptyParagraphsStayVisible() {
        let two = "Alpha\n\n\nBeta\n"
        let twoRich = MacMarkdown.render(two), twoBlanks = blankRows(twoRich)
        XCTAssertEqual(twoBlanks.count, 2)
        XCTAssertNotNil(MacBlankSeparator.collapsedHeight(twoRich, row: twoBlanks[0]))
        XCTAssertNil(MacBlankSeparator.collapsedHeight(twoRich, row: twoBlanks[1]), "A deliberate extra blank line stays visible")
        XCTAssertEqual(MacMarkdown.markdown(twoRich), two)

        let three = "Alpha\n\n\n\nBeta\n"
        let threeRich = MacMarkdown.render(three), threeBlanks = blankRows(threeRich)
        XCTAssertEqual(threeBlanks.count, 3)
        XCTAssertNotNil(MacBlankSeparator.collapsedHeight(threeRich, row: threeBlanks[0]), "Leading separator after Alpha collapses")
        XCTAssertNil(MacBlankSeparator.collapsedHeight(threeRich, row: threeBlanks[1]), "Inner empty paragraph stays full height")
        XCTAssertNotNil(MacBlankSeparator.collapsedHeight(threeRich, row: threeBlanks[2]), "Trailing separator before Beta collapses")
        XCTAssertEqual(MacMarkdown.markdown(threeRich), three)

        let four = "Alpha\n\n\n\n\nBeta\n"
        let fourRich = MacMarkdown.render(four), fourBlanks = blankRows(fourRich)
        XCTAssertEqual(fourBlanks.count, 4)
        XCTAssertNotNil(MacBlankSeparator.collapsedHeight(fourRich, row: fourBlanks[0]))
        XCTAssertNil(MacBlankSeparator.collapsedHeight(fourRich, row: fourBlanks[1]))
        XCTAssertNil(MacBlankSeparator.collapsedHeight(fourRich, row: fourBlanks[2]))
        XCTAssertNotNil(MacBlankSeparator.collapsedHeight(fourRich, row: fourBlanks[3]))
        XCTAssertEqual(MacMarkdown.markdown(fourRich), four)
    }

    func testSoftLinesAndLooseListsKeepTheirLayout() {
        let soft = MacMarkdown.render("One\nTwo\nThree\n")
        XCTAssertTrue(blankRows(soft).isEmpty)
        let loose = "- Alpha\n\n- Beta\n"
        let rich = MacMarkdown.render(loose)
        for row in blankRows(rich) { XCTAssertNotNil(MacBlankSeparator.collapsedHeight(rich, row: row), "A loose list gap is a block separator too") }
        XCTAssertEqual(MacMarkdown.markdown(rich), loose)
    }

    func testStructuralRowsAndCardNeighboursKeepTheirFullHeight() {
        let cases = [
            "> One\n>\n> Two\n",
            "Intro\n\n```swift\nlet a = 1\n```\n\nAfter\n",
            "Intro\n\n| A | B |\n| - | - |\n| 1 | 2 |\n\nAfter\n",
            "Intro\n\n---\n\nAfter\n",
            "\nLeading blank\n",
        ]
        for source in cases {
            let rich = MacMarkdown.render(source)
            for row in blankRows(rich) {
                XCTAssertNil(MacBlankSeparator.collapsedHeight(rich, row: row), "\(source.debugDescription) row \(row)")
            }
            XCTAssertEqual(MacMarkdown.markdown(rich), source)
        }
    }

    func testIntentionalEmptyParagraphIsContentNotASeparator() {
        let source = "Alpha\n\n\u{200B}\n\nBeta\n"
        let rich = MacMarkdown.render(source), raw = rich.string as NSString
        let anchor = raw.paragraphRange(for: NSRange(location: raw.range(of: "Beta").location - 2, length: 0))
        XCTAssertNil(MacBlankSeparator.collapsedHeight(rich, row: anchor.location))
        for row in blankRows(rich) where rich.attribute(.macEmptyParagraph, at: row, effectiveRange: nil) == nil {
            XCTAssertNotNil(MacBlankSeparator.collapsedHeight(rich, row: row), "\(row) in \(raw.debugDescription)")
        }
        XCTAssertEqual(MacMarkdown.markdown(rich), source)
    }

    // MARK: Hosted editor

    private func withEditor(_ markdown: String, source: Bool = false, _ operation: (NSTextView, MacRichEditor.Coordinator, NSWindow) throws -> Void) throws {
        let editor = MacRichEditor(markdown: markdown, source: source, editable: true, onChange: { _ in }, onLink: { _ in })
        let host = NSHostingView(rootView: editor)
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 900, height: 900), styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false; window.contentView = host; window.orderFront(nil)
        defer { window.contentView = nil; window.close() }
        func textView(_ view: NSView) -> NSTextView? { (view as? NSTextView) ?? view.subviews.lazy.compactMap { textView($0) }.first }
        for _ in 0..<30 where textView(host) == nil { host.layoutSubtreeIfNeeded(); RunLoop.current.run(until: Date().addingTimeInterval(0.01)) }
        let view = try XCTUnwrap(textView(host)), coordinator = try XCTUnwrap(view.delegate as? MacRichEditor.Coordinator)
        window.makeFirstResponder(view)
        for _ in 0..<5 { host.layoutSubtreeIfNeeded(); RunLoop.current.run(until: Date().addingTimeInterval(0.01)) }
        try operation(view, coordinator, window)
        if let directory = ProcessInfo.processInfo.environment["ZERUS_SEPARATOR_SNAPSHOTS"] {
            window.displayIfNeeded()
            if let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds) {
                host.cacheDisplay(in: host.bounds, to: rep)
                try rep.representation(using: .png, properties: [:])?.write(to: URL(fileURLWithPath: directory).appendingPathComponent(name.filter { $0.isLetter || $0.isNumber } + ".png"))
            }
        }
    }

    private func fragment(_ view: NSTextView, at location: Int) -> NSRect {
        let manager = view.layoutManager!
        manager.ensureLayout(for: view.textContainer!)
        let length = (view.string as NSString).length
        if location >= length {
            // The caret after a final newline sits on AppKit's extra fragment;
            // otherwise it is on the last line of text.
            if length == 0 || (view.string as NSString).character(at: length - 1) == 10 { return manager.extraLineFragmentRect }
            return manager.lineFragmentRect(forGlyphAt: manager.glyphIndexForCharacter(at: length - 1), effectiveRange: nil)
        }
        return manager.lineFragmentRect(forGlyphAt: manager.glyphIndexForCharacter(at: location), effectiveRange: nil)
    }

    private func press(_ view: NSTextView, _ window: NSWindow, _ keys: String) {
        for character in keys {
            let chars: String, code: UInt16, flags: NSEvent.ModifierFlags
            switch character {
            case "⏎": chars = "\r"; code = 36; flags = []
            case "↵": chars = "\r"; code = 36; flags = [.shift]
            case "↓": chars = String(Character(UnicodeScalar(NSDownArrowFunctionKey)!)); code = 125; flags = [.numericPad, .function]
            case "↑": chars = String(Character(UnicodeScalar(NSUpArrowFunctionKey)!)); code = 126; flags = [.numericPad, .function]
            case "⌫": chars = "\u{7f}"; code = 51; flags = []
            default: chars = String(character); code = character == " " ? 49 : 0; flags = []
            }
            for type in [NSEvent.EventType.keyDown, .keyUp] {
                let event = NSEvent.keyEvent(with: type, location: .zero, modifierFlags: flags, timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: window.windowNumber, context: nil, characters: chars, charactersIgnoringModifiers: chars, isARepeat: false, keyCode: code)!
                if type == .keyDown { view.keyDown(with: event) } else { view.keyUp(with: event) }
            }
        }
    }

    private func location(of text: String, in view: NSTextView) -> Int { (view.string as NSString).range(of: text).location }

    /// Re-laying the rows after an edit must not scroll the note away and
    /// back: AppKit's round trip showed as the whole note jumping while typing.
    func testTypingNeverMovesTheScrollPosition() throws {
        let blocks = (0..<40).map { "Paragraph \($0) keeps the note taller than the window." } + ["Typing target.", "## Supervisor", "Closing paragraph."]
        try withEditor(blocks.joined(separator: "\n\n") + "\n") { view, _, window in
            let clip = try XCTUnwrap(view.enclosingScrollView?.contentView)
            view.scrollToEndOfDocument(nil)
            view.setSelectedRange(NSRange(location: NSMaxRange((view.string as NSString).range(of: "Typing target.")), length: 0))
            view.layoutManager?.ensureLayout(for: try XCTUnwrap(view.textContainer))
            RunLoop.current.run(until: Date().addingTimeInterval(0.05))
            let origin = clip.bounds.origin
            XCTAssertGreaterThan(origin.y, 0, "The note must be scrolled for this test to mean anything")
            let caret = view.convert(window.convertFromScreen(view.firstRect(forCharacterRange: view.selectedRange(), actualRange: nil)), from: nil)
            XCTAssertTrue(view.visibleRect.contains(NSPoint(x: caret.midX, y: caret.midY)), "The caret starts on screen")
            var moves: [CGFloat] = []
            clip.postsBoundsChangedNotifications = true
            let observer = NotificationCenter.default.addObserver(forName: NSView.boundsDidChangeNotification, object: clip, queue: nil) { _ in
                MainActor.assumeIsolated { moves.append(clip.bounds.origin.y) }
            }
            defer { NotificationCenter.default.removeObserver(observer) }
            press(view, window, " this is jumping")
            XCTAssertEqual(moves, [], "Typing with the caret on screen must not scroll")
            XCTAssertEqual(clip.bounds.origin, origin)
            XCTAssertTrue(view.string.contains("Typing target. this is jumping"))
        }
    }

    func testCaretExcludesLineSpacingWithoutMovingText() throws {
        let body = Array(repeating: "This is the person that is", count: 12).joined(separator: " ")
        try withEditor("# Heading\n" + body + "\nLast") { view, _, window in
            let manager = try XCTUnwrap(view.layoutManager)
            let text = view.attributedString()
            let start = location(of: "This", in: view)
            let last = location(of: "Last", in: view)
            let end = last - 1
            let first = fragment(view, at: start)
            XCTAssertGreaterThan(fragment(view, at: end).minY, first.minY, "Exercise wrapped text")
            for index in [location(of: "Heading", in: view), start, end, last] {
                let font = try XCTUnwrap(text.attribute(.font, at: index, effectiveRange: nil) as? NSFont)
                let range = NSRange(location: index, length: 0)
                view.setSelectedRange(range)
                let screen = view.firstRect(forCharacterRange: range, actualRange: nil)
                let caret = view.convert(window.convertFromScreen(screen), from: nil)
                let glyph = manager.glyphIndexForCharacter(at: index)
                let baseline = fragment(view, at: index).minY + manager.location(forGlyphAt: glyph).y
                XCTAssertEqual(caret.minY - view.textContainerOrigin.y + manager.defaultBaselineOffset(for: font), baseline, accuracy: 0.5)
                XCTAssertEqual(caret.height, manager.defaultLineHeight(for: font), accuracy: 0.5)
            }
            let bodyFont = try XCTUnwrap(text.attribute(.font, at: start, effectiveRange: nil) as? NSFont)
            XCTAssertEqual(first.height, manager.defaultLineHeight(for: bodyFont) + MacTypography.current.lineSpacing, accuracy: 0.5)
        }
    }

    func testStoryDrawsSeparatorsAsSpacingInTheEditor() throws {
        try withEditor(story) { view, coordinator, _ in
            let rich = view.attributedString()
            for row in blankRows(rich) {
                let expected = try XCTUnwrap(MacBlankSeparator.collapsedHeight(rich, row: row))
                XCTAssertEqual(fragment(view, at: row).height, expected, accuracy: 0.5, "row \(row)")
            }
            // Body paragraph to body paragraph: its own spacing plus one separator,
            // far less than the former full empty row.
            let wireID = location(of: "WireID already", in: view)
            let first = fragment(view, at: wireID - 2), second = fragment(view, at: wireID)
            let separator = try XCTUnwrap(MacBlankSeparator.collapsedHeight(rich, row: wireID - 1))
            XCTAssertEqual(second.minY - first.maxY, separator, accuracy: 0.5)
            XCTAssertLessThan(second.minY - first.maxY, 15)
            XCTAssertEqual(coordinator.lastMarkdown, story, "Loading must not rewrite the note")
        }
    }

    func testReturnCreatesAMarkdownParagraphWithoutDoubleJumpOrReflow() throws {
        let source = "# Title\n\nFirst\n\n## Inspector\n"
        try withEditor(source) { view, coordinator, window in
            let normal = fragment(view, at: location(of: "First", in: view)).height
            let inspectorBefore = fragment(view, at: location(of: "Inspector", in: view)).minY
            let separatorBefore = fragment(view, at: location(of: "Inspector", in: view) - 1).height
            XCTAssertLessThan(separatorBefore, normal / 2)

            view.setSelectedRange(NSRange(location: NSMaxRange((view.string as NSString).range(of: "First")), length: 0))
            press(view, window, "⏎")
            let caret = view.selectedRange().location
            let newLineY = fragment(view, at: caret).minY
            let inspectorAfterReturn = fragment(view, at: location(of: "Inspector", in: view)).minY
            // Leading and trailing separators both stay collapsed; Inspector moves
            // down by exactly one new paragraph row plus one collapsed separator.
            XCTAssertEqual(fragment(view, at: caret).height, normal, accuracy: 0.5)
            XCTAssertEqual(fragment(view, at: caret - 1).height, separatorBefore, accuracy: 0.5, "Leading separator collapses immediately")
            XCTAssertEqual(fragment(view, at: caret + 1).height, separatorBefore, accuracy: 0.5, "Existing separator before Inspector stays collapsed")
            XCTAssertEqual(inspectorAfterReturn - inspectorBefore, normal + separatorBefore, accuracy: 0.5, "No double-line jump on Return")

            // Arrow navigation away and back must not reflow the layout.
            press(view, window, "↓")
            XCTAssertEqual(view.selectedRange().location, location(of: "Inspector", in: view), "Down skips the collapsed trailing separator")
            XCTAssertEqual(fragment(view, at: location(of: "Inspector", in: view)).minY, inspectorAfterReturn, accuracy: 0.5, "Leaving the empty paragraph must not snap Inspector")
            press(view, window, "↑")
            XCTAssertEqual(view.selectedRange().location, caret, "Up returns cleanly to the empty paragraph")
            XCTAssertEqual(fragment(view, at: location(of: "Inspector", in: view)).minY, inspectorAfterReturn, accuracy: 0.5)

            // Backspace once on the empty paragraph restores the original note and layout.
            press(view, window, "⌫")
            XCTAssertEqual(coordinator.lastMarkdown, source, "One Backspace removes the new paragraph without eating the original separator")
            XCTAssertEqual(fragment(view, at: location(of: "Inspector", in: view)).minY, inspectorBefore, accuracy: 0.5)

            // Return again and type a new paragraph without moving a single pixel.
            press(view, window, "⏎")
            let writeAt = view.selectedRange().location
            XCTAssertEqual(fragment(view, at: writeAt).minY, newLineY, accuracy: 0.5)
            for character in "Second" {
                press(view, window, String(character))
                XCTAssertEqual(fragment(view, at: writeAt).minY, newLineY, accuracy: 0.5, "The line being written stays still")
                XCTAssertEqual(fragment(view, at: location(of: "Inspector", in: view)).minY, inspectorAfterReturn, accuracy: 0.5, "Following heading stays still while typing")
            }
            XCTAssertEqual(coordinator.lastMarkdown, "# Title\n\nFirst\n\nSecond\n\n## Inspector\n")
            let below = location(of: "Inspector", in: view) - 1
            XCTAssertNotNil(MacBlankSeparator.collapsedHeight(view.attributedString(), row: below))
            XCTAssertLessThan(fragment(view, at: below).height, normal / 2)
            for _ in 0..<12 where coordinator.lastMarkdown != source { coordinator.action("undo") }
            XCTAssertEqual(coordinator.lastMarkdown, source)
            let rich = view.attributedString()
            for row in blankRows(rich) {
                if let height = MacBlankSeparator.collapsedHeight(rich, row: row), row != view.selectedRange().location {
                    XCTAssertEqual(fragment(view, at: row).height, height, accuracy: 0.5, "Undo leaves separators drawn as spacing")
                }
            }
        }
    }

    func testWritingAStoryByHandAtTheEndOfANote() throws {
        try withEditor("# Title\n") { view, coordinator, window in
            view.setSelectedRange(NSRange(location: NSMaxRange((view.string as NSString).range(of: "Title")), length: 0))
            let typed = "⏎Problem text.⏎# Acceptance Criteria⏎- First⏎Second⏎"
            for key in typed {
                let caret = view.selectedRange().location, before = fragment(view, at: caret).minY
                press(view, window, String(key))
                if key != "⏎" {
                    XCTAssertEqual(fragment(view, at: view.selectedRange().location).minY, before, accuracy: 0.5, "Typing \(key) moved the current line")
                }
            }
            XCTAssertEqual(coordinator.lastMarkdown, "# Title\n\nProblem text.\n\n# Acceptance Criteria\n\n- First\n- Second\n- \n")
            let rich = view.attributedString()
            let separators = blankRows(rich).filter { MacBlankSeparator.collapsedHeight(rich, row: $0) != nil }
            XCTAssertEqual(separators.count, 3, "Each blank line between blocks is drawn as spacing")
            for row in separators { XCTAssertLessThan(fragment(view, at: row).height, 16) }
        }
    }

    func testShiftReturnInsertsSoftNewlineAcrossBlocksAndKeepsSourceModeLiteral() throws {
        try withEditor("Alpha\n\n## Inspector\n") { view, coordinator, window in
            let inspectorBefore = fragment(view, at: location(of: "Inspector", in: view)).minY
            let sepBefore = fragment(view, at: location(of: "Inspector", in: view) - 1).height
            view.setSelectedRange(NSRange(location: 5, length: 0))
            press(view, window, "↵Beta")
            XCTAssertEqual(coordinator.lastMarkdown, "Alpha  \nBeta\n\n## Inspector\n")
            XCTAssertEqual(fragment(view, at: location(of: "Inspector", in: view) - 1).height, sepBefore, accuracy: 0.5, "Soft newline keeps the separator below collapsed")
            XCTAssertLessThan(fragment(view, at: location(of: "Inspector", in: view)).minY - inspectorBefore, 30, "Soft newline adds only one wrapped line, not a paragraph gap")
            // Backspacing the soft newline returns cleanly.
            for _ in 0..<5 { press(view, window, "⌫") }
            XCTAssertEqual(coordinator.lastMarkdown, "Alpha\n\n## Inspector\n")
            XCTAssertEqual(fragment(view, at: location(of: "Inspector", in: view)).minY, inspectorBefore, accuracy: 0.5)
        }
        try withEditor("- First\n") { view, coordinator, window in
            view.setSelectedRange(NSRange(location: NSMaxRange((view.string as NSString).range(of: "First")), length: 0))
            press(view, window, "↵more")
            XCTAssertEqual(coordinator.lastMarkdown, "- First  \n  more\n")
        }
        try withEditor("> First\n") { view, coordinator, window in
            view.setSelectedRange(NSRange(location: NSMaxRange((view.string as NSString).range(of: "First")), length: 0))
            press(view, window, "↵more")
            XCTAssertEqual(coordinator.lastMarkdown, "> First  \n> more\n")
        }
        try withEditor("Alpha\n", source: true) { view, coordinator, window in
            view.setSelectedRange(NSRange(location: 5, length: 0))
            press(view, window, "↵Beta")
            XCTAssertEqual(coordinator.lastMarkdown, "Alpha\nBeta\n", "Source mode keeps Shift+Return as a plain newline")
            XCTAssertFalse(view.string.contains("\u{2028}"))
        }
    }

    func testExtraReturnsStayVisibleSpace() throws {
        try withEditor("First\n\nLast\n") { view, coordinator, window in
            let normal = fragment(view, at: 0).height
            view.setSelectedRange(NSRange(location: 5, length: 0))
            press(view, window, "⏎⏎X")
            let raw = view.string as NSString
            XCTAssertEqual(coordinator.lastMarkdown, "First\n\n\nX\n\nLast\n")
            XCTAssertLessThan(fragment(view, at: 6).height, normal / 2, "The first blank line is spacing")
            XCTAssertEqual(fragment(view, at: 7).height, normal, accuracy: 0.5, "The extra blank line stays a full row")
            XCTAssertEqual(raw.substring(with: NSRange(location: 8, length: 1)), "X")
        }
    }

    func testArrowKeysPassOverSeparatorsWithoutMovingTheLayout() throws {
        try withEditor(story) { view, coordinator, window in
            let raw = view.string as NSString
            let rows = [location(of: "Every", in: view), location(of: "WireID", in: view), location(of: "Acceptance", in: view)]
            let before = rows.map { fragment(view, at: $0).minY }
            func onBlankRow() -> Bool {
                let caret = view.selectedRange().location
                return caret < raw.length && raw.paragraphRange(for: NSRange(location: caret, length: 0)).length == 1
            }
            view.setSelectedRange(NSRange(location: 0, length: 0))
            var visited: [Int] = []
            for _ in 0..<12 {
                press(view, window, "↓")
                XCTAssertFalse(onBlankRow(), "The gap between blocks is not a line to stop on")
                XCTAssertEqual(rows.map { fragment(view, at: $0).minY }, before, "Navigation must not reflow the note")
                visited.append(raw.paragraphRange(for: NSRange(location: min(view.selectedRange().location, raw.length - 1), length: 0)).location)
            }
            for row in [rows[0], rows[2]] { XCTAssertTrue(visited.contains(row), "Down reaches every block") }
            for _ in 0..<12 { press(view, window, "↑"); XCTAssertFalse(onBlankRow()) }
            XCTAssertEqual(view.selectedRange().location, 0)
            // Left and right step straight between the neighbouring blocks.
            let heading = location(of: "Acceptance Criteria", in: view), end = heading - 2
            view.setSelectedRange(NSRange(location: heading, length: 0))
            view.moveLeft(nil); XCTAssertEqual(view.selectedRange().location, end)
            view.moveRight(nil); XCTAssertEqual(view.selectedRange().location, heading)
            XCTAssertEqual(rows.map { fragment(view, at: $0).minY }, before)
            XCTAssertEqual(coordinator.lastMarkdown, story)
        }
    }

    func testCaretOnASeparatorKeepsTextHeight() throws {
        try withEditor(story) { view, _, window in
            let manager = try XCTUnwrap(view.layoutManager)
            let rows = [location(of: "Every", in: view), location(of: "WireID", in: view), location(of: "Acceptance", in: view)]
            let before = rows.map { fragment(view, at: $0).minY }
            for row in blankRows(view.attributedString()) {
                let font = try XCTUnwrap(view.attributedString().attribute(.font, at: row, effectiveRange: nil) as? NSFont)
                let range = NSRange(location: row, length: 0)
                view.setSelectedRange(range)
                let caret = view.convert(window.convertFromScreen(view.firstRect(forCharacterRange: range, actualRange: nil)), from: nil)
                let gap = fragment(view, at: row).offsetBy(dx: 0, dy: view.textContainerOrigin.y)
                XCTAssertLessThan(gap.height, 15, "The row itself stays spacing")
                XCTAssertEqual(caret.height, manager.defaultLineHeight(for: font), accuracy: 0.5, "The caret must not shrink to the gap")
                XCTAssertEqual(caret.midY, gap.midY, accuracy: 1, "The caret is centred on the gap")
            }
            XCTAssertEqual(rows.map { fragment(view, at: $0).minY }, before, "A taller caret must not reflow the note")
        }
    }

    func testMidParagraphReturnAndBackspaceAreSymmetrical() throws {
        try withEditor("FirstSecond\n") { view, coordinator, window in
            let normal = fragment(view, at: 0).height
            view.setSelectedRange(NSRange(location: 5, length: 0))
            press(view, window, "⏎")
            XCTAssertEqual(coordinator.lastMarkdown, "First\n\nSecond\n")
            XCTAssertLessThan(fragment(view, at: 6).height, normal / 2, "The separator between split paragraphs collapses immediately")
            press(view, window, "⌫")
            XCTAssertEqual(coordinator.lastMarkdown, "FirstSecond\n", "Backspace at the start of the second paragraph merges them back in one step")
            XCTAssertEqual(view.selectedRange(), NSRange(location: 5, length: 0))
            coordinator.action("undo")
            XCTAssertEqual(coordinator.lastMarkdown, "First\n\nSecond\n")
            coordinator.action("undo")
            XCTAssertEqual(coordinator.lastMarkdown, "FirstSecond\n")
        }
        try withEditor("First\n\nLast\n") { view, coordinator, window in
            view.setSelectedRange(NSRange(location: 5, length: 0))
            press(view, window, "⏎⏎")
            XCTAssertEqual(coordinator.lastMarkdown, "First\n\n\n\n\nLast\n")
            // Backspacing at the start of Last removes one visible empty paragraph at a time.
            view.setSelectedRange(NSRange(location: location(of: "Last", in: view), length: 0))
            press(view, window, "⌫")
            XCTAssertEqual(coordinator.lastMarkdown, "First\n\n\n\nLast\n")
            press(view, window, "⌫")
            XCTAssertEqual(coordinator.lastMarkdown, "First\n\nLast\n")
            press(view, window, "⌫")
            XCTAssertEqual(coordinator.lastMarkdown, "FirstLast\n")
        }
    }

    func testSourceModeKeepsEveryLine() throws {
        try withEditor(story, source: true) { view, coordinator, _ in
            let raw = view.string as NSString
            var offset = 0, heights: Set<Int> = []
            while offset < raw.length {
                let row = raw.paragraphRange(for: NSRange(location: offset, length: 0))
                if row.length == 1 { heights.insert(Int(fragment(view, at: row.location).height.rounded())) }
                offset = NSMaxRange(row)
            }
            XCTAssertEqual(heights.count, 1, "Source shows Markdown blank lines as they are")
            XCTAssertGreaterThan(heights.first ?? 0, 12)
            XCTAssertEqual(coordinator.lastMarkdown, story)
        }
    }
}
