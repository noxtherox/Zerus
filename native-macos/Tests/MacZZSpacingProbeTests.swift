import XCTest
import SwiftUI
@testable import Zerus_Native

@MainActor
final class MacZZSpacingProbeTests: XCTestCase {
    func testProbeHosted() async throws {
        for (lh, ps, tight) in [(1.6, 0.75, false)] { UserDefaults.standard.set(110, forKey: "zerus.mac.noteTextSize"); defer { UserDefaults.standard.removeObject(forKey: "zerus.mac.noteTextSize") }
            let d = UserDefaults.standard
            d.set(lh, forKey: MacTypography.keys.lineHeight); d.set(ps, forKey: MacTypography.keys.paragraphSpacing); d.set(tight, forKey: MacTypography.keys.tightLists)
            MacTypography.refresh(); print("LINE CONFIG", lh, ps, tight)
            try await run()
        }
        for k in [MacTypography.keys.lineHeight, MacTypography.keys.paragraphSpacing, MacTypography.keys.tightLists] { UserDefaults.standard.removeObject(forKey: k) }
        MacTypography.refresh()
    }
    func run() async throws {
        let source = "---\nzerus-id: b665a0b7-2a6f-438f-b4f0-30ca12b0f602\nInitiative: \"zerus:01a26052-921b-7153-a300-63c3cacb5970|WeldCloud LP21 improvements\"\nPush to JIRA: true\nPush to ADO: true\nJIRA Key: DS-727\nJIRA URL: https://esabgrnd.jira.com/browse/DS-727\nAssignee: \"zerus:019f86fc-a6e5-7a63-a3ca-343da9512c9d|Patrick Kammel\"\n---\n# Fine-tuning of WeldCloud AI Chat functions and AI Parser for digitalization\nThis work item is meant to recreate user workflows from real customers and work with the AI chats to review the performance of the harness to provide answers that are meaningful for the customer - AI Chat\nThe work item is also meant to improve the performance of the AI Digitizer’s parsing capabilities.\nFrom the learnings we will acquire new knowledge of how customers interact with AI and how we can implement new workflows within the AI chat (e.g. multi-step workflows, tool calling, field editing)\n# Acceptance Criteria\n* AI Chat shall be able to respond to more complex or unexpected customer inquiries\n* AI Digitizer shall be able to understand documents better and assign values to fields more accurately\n"
        let root = FileManager.default.temporaryDirectory.appendingPathComponent("Zerus-probe-" + UUID().uuidString)
        let url = root.appendingPathComponent("Work/A.md")
        try FileManager.default.createDirectory(at: url.deletingLastPathComponent(), withIntermediateDirectories: true)
        try Data(source.utf8).write(to: url)
        defer { try? FileManager.default.removeItem(at: root) }
        let store = MacWorkspace(); await store.openVault(root)
        do {
            await store.openNote("Work/A.md")
            let host = NSHostingView(rootView: MacWorkspaceView(store: store))
            let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 1400, height: 850), styleMask: .borderless, backing: .buffered, defer: false)
            window.isReleasedWhenClosed = false; window.contentView = host; window.orderFront(nil)
            defer { window.contentView = nil; window.close() }
            func settle() async throws { for _ in 0..<25 { host.layoutSubtreeIfNeeded(); try await Task.sleep(for: .milliseconds(20)) } }
            func editor(_ node: NSView) -> NSTextView? {
                if let text = node as? NSTextView, text.isEditable { return text }
                return node.subviews.lazy.compactMap(editor).first
            }
            try await settle()
            let view = try XCTUnwrap(editor(host))
            window.makeFirstResponder(view)
            func dump(_ tag: String) {
                let lm = view.layoutManager!; let s = view.string as NSString
                var g = 0
                while g < lm.numberOfGlyphs {
                    var r = NSRange(); let rect = lm.lineFragmentRect(forGlyphAt: g, effectiveRange: &r)
                    let cr = lm.characterRange(forGlyphRange: r, actualGlyphRange: nil)
                    let st = view.textStorage!.attribute(.paragraphStyle, at: cr.location, effectiveRange: nil) as? NSParagraphStyle
                    print("LINE", tag, String(s.substring(with: cr).prefix(30)).debugDescription, rect.minY, rect.height, st?.paragraphSpacing ?? -1, st?.lineSpacing ?? -1)
                    g = NSMaxRange(r)
                }
            }
            dump("load")
            let end = NSMaxRange((view.string as NSString).range(of: "fields more accurately"))
            view.setSelectedRange(NSRange(location: end, length: 0))
            for chunk in ["\n", "N", "e", "w", " ", "\n", "d", "\n", "d", "\n"] {
                let code: UInt16 = chunk == "\n" ? 36 : chunk == " " ? 49 : 0
                let chars = chunk == "\n" ? "\r" : chunk
                for type in [NSEvent.EventType.keyDown, .keyUp] {
                    let e = NSEvent.keyEvent(with: type, location: .zero, modifierFlags: [], timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: window.windowNumber, context: nil, characters: chars, charactersIgnoringModifiers: chars, isARepeat: false, keyCode: code)!
                    if type == .keyDown { view.keyDown(with: e) } else { view.keyUp(with: e) }
                }
                window.displayIfNeeded()
                let lm = view.layoutManager!
                var g = lm.glyphIndexForCharacter(at: (view.string as NSString).range(of: "• AI Digitizer").location), out: [String] = []
                while g < lm.numberOfGlyphs && lm.isValidGlyphIndex(g) {
                    var r = NSRange(); let rect = lm.lineFragmentRect(forGlyphAt: g, effectiveRange: &r, withoutAdditionalLayout: true)
                    out.append("\(Int(rect.minY))/\(rect.height)"); g = NSMaxRange(r)
                }
                print("LINE step", chunk.debugDescription, out.joined(separator: " "))
                try await settle()
                window.displayIfNeeded()
            }
            dump("after")
            let dir = "/private/tmp/claude-501/-Users-tiagopereira--t3-worktrees-Zerus-remote-legacy-t3-b2b648b6-77461ba3e2b4172b/f978fa2b-109d-4ed3-95be-36006111b7ac/scratchpad/"
            let proc = Process(); proc.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
            proc.arguments = ["-x", "-o", "-l", String(window.windowNumber), dir + "live.png"]; try proc.run(); proc.waitUntilExit(); print("LINE capture", proc.terminationStatus)
            let rep = host.bitmapImageRepForCachingDisplay(in: host.bounds)!; host.cacheDisplay(in: host.bounds, to: rep)
            try rep.representation(using: .png, properties: [:])!.write(to: URL(fileURLWithPath: dir + "fresh.png"))
        }
    }
}
