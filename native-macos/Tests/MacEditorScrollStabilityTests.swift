import XCTest
import SwiftUI
@testable import Zerus_Native

private struct MacScrollStabilityFixture: View {
    @State var markdown: String
    let preferences: UserDefaults
    var body: some View {
        MacRichEditor(markdown: markdown, source: false, editable: true, images: [:], onChange: { markdown = $0 }, onLink: { _ in })
            .defaultAppStorage(preferences)
    }
}

@MainActor
final class MacEditorScrollStabilityTests: XCTestCase {
    /// Editing in the middle of a long note must leave the text above the
    /// caret where it is on screen. Structural edits replace the whole text
    /// storage; with estimated offscreen heights that made the writing jump.
    func testEditingInAScrolledNoteKeepsTheTextAboveTheCaretInPlace() throws {
        let suite = "Zerus-scroll-" + UUID().uuidString
        let preferences = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { preferences.removePersistentDomain(forName: suite) }
        let prose = "The operator interface will allow the welder to define these parameters for administrative purposes, but will also allow the customer to keep track of welding parameters used for each individual weld across every station of the plant."
        var markdown = "# Operator Interface\n\n"
        for section in 0..<12 {
            markdown += "## Section \(section)\n\n\(prose)\n\n- Signing a paper \(section)\n- Writing down numbers \(section)\n\n\(prose) \(prose)\n\n"
            markdown += "1. Welder starts shift \(section)\n2. Welder opens up the link \(section) \(prose)\n\n   1. Chooses a part \(section)\n   2. Fetches the part \(section)\n3. Welder reports part \(section)\n\n"
            markdown += "| A | B |\n| --- | --- |\n| One \(section) | Two |\n\n```swift\nlet value = \(section)\n```\n\n"
        }
        let host = NSHostingView(rootView: MacScrollStabilityFixture(markdown: markdown, preferences: preferences))
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 900, height: 700), styleMask: .borderless, backing: .buffered, defer: false)
        window.isReleasedWhenClosed = false; window.contentView = host
        defer { window.contentView = nil; window.close() }
        func textView(_ view: NSView) -> NSTextView? { (view as? NSTextView) ?? view.subviews.lazy.compactMap { textView($0) }.first }
        func settle() { for _ in 0..<6 { host.layoutSubtreeIfNeeded(); host.displayIfNeeded(); RunLoop.current.run(until: Date().addingTimeInterval(0.01)) } }
        for _ in 0..<20 where textView(host) == nil { settle() }
        let view = try XCTUnwrap(textView(host)), scroll = try XCTUnwrap(view.enclosingScrollView)
        let manager = try XCTUnwrap(view.layoutManager)
        window.makeFirstResponder(view); settle()
        /// Distance from the top of the viewport to the line holding `text`.
        func offset(of text: String) throws -> CGFloat {
            let range = (view.string as NSString).range(of: text)
            XCTAssertNotEqual(range.location, NSNotFound, text)
            let glyph = manager.glyphIndexForCharacter(at: range.location)
            return manager.lineFragmentRect(forGlyphAt: glyph, effectiveRange: nil).minY + view.textContainerOrigin.y - scroll.contentView.bounds.minY
        }
        for section in [5, 9, 2] {
            let item = (view.string as NSString).range(of: "Welder reports part \(section)")
            XCTAssertNotEqual(item.location, NSNotFound)
            // Arrive the way a reader does: scroll there, then click.
            view.scrollRangeToVisible(item); settle()
            var origin = scroll.contentView.bounds.origin; origin.y += 180
            scroll.contentView.scroll(to: origin); scroll.reflectScrolledClipView(scroll.contentView); settle()
            view.setSelectedRange(NSRange(location: NSMaxRange(item), length: 0)); settle()
            let anchor = "Fetches the part \(section)"
            let start = try offset(of: anchor)
            XCTAssertGreaterThan(start, 0); XCTAssertLessThan(start, scroll.contentView.bounds.height)
            func check(_ step: String) throws {
                settle()
                XCTAssertEqual(try offset(of: anchor), start, accuracy: 1, "\(step) moved the text above the caret (section \(section))")
            }
            view.insertNewline(nil); try check("Enter at the end of a list item")
            view.insertNewline(nil); try check("Enter on the empty item")
            for character in "At this" { view.insertText(String(character), replacementRange: view.selectedRange()); try check("Typing") }
            view.insertNewline(nil); try check("Enter after a paragraph")
            view.deleteBackward(nil); try check("Backspace")
        }
    }
}
