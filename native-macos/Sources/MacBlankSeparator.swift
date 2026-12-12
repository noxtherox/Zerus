import AppKit

/// Markdown separates blocks with one blank line. The native document keeps
/// that line as its own row so the source round-trips byte for byte, but a
/// full empty row reads as an extra line break. The first blank row after
/// content is therefore drawn as paragraph spacing instead. Further blank rows
/// keep their full height, so deliberate extra space stays visible.
///
/// This is presentation only: text storage, selection and Markdown export
/// never depend on it.
enum MacBlankSeparator {
    /// The drawn height of the blank row starting at `location`, or nil when
    /// that row keeps its ordinary height.
    static func collapsedHeight(_ text: NSAttributedString, row location: Int) -> CGFloat? {
        guard location > 0, location < text.length else { return nil }
        let raw = text.string as NSString
        guard raw.character(at: location) == 10,
              raw.paragraphRange(for: NSRange(location: location, length: 0)) == NSRange(location: location, length: 1) else { return nil }
        let attrs = text.attributes(at: location, effectiveRange: nil)
        guard ownsSpacing(attrs) else { return nil }
        // Only the first blank row after content becomes spacing.
        let previous = raw.paragraphRange(for: NSRange(location: location - 1, length: 0))
        let before = text.attributes(at: previous.location, effectiveRange: nil)
        guard hasContent(raw.substring(with: previous)) || before[.macEmptyParagraph] as? Bool == true,
              !isCard(before) else { return nil }
        // Cards draw their frame beyond their glyphs; keep their full gap.
        if location + 1 < text.length, isCard(text.attributes(at: location + 1, effectiveRange: nil)) { return nil }
        // One height everywhere, so turning the next line into a heading or
        // list while typing never moves it. Headings add their own spacing.
        let font = attrs[.font] as? NSFont ?? MacMarkdown.font("")
        return (font.pointSize * CGFloat(max(0.5, MacTypography.current.paragraphSpacing))).rounded()
    }

    private static func hasContent(_ row: String) -> Bool {
        row.contains("\u{FFFC}") || !row.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty
    }

    private static func isCard(_ attrs: [NSAttributedString.Key: Any]) -> Bool {
        [.macCode, .macTable, .macRule, .macRuleGap, .macListCard].contains { attrs[$0] != nil }
    }

    /// A plain root or list gap. Quote gaps draw the quote's own structure,
    /// and intentional empty paragraphs are content rather than separators.
    private static func ownsSpacing(_ attrs: [NSAttributedString.Key: Any]) -> Bool {
        guard !isCard(attrs), attrs[.attachment] == nil, attrs[.macEmptyParagraph] as? Bool != true,
              attrs[.macUnterminated] as? Bool != true else { return false }
        let block = attrs[.macBlock] as? String ?? ""
        let context = attrs[.macListContext] as? MacListContext
        if block.contains(">") || context.map({ $0.textBlock.contains(">") || $0.suffix.contains(">") || !$0.quoteParents.isEmpty }) == true { return false }
        return MacBlockPrefix(block)?.heading != true
    }
}
