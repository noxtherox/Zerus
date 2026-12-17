import AppKit

/// Markdown separates blocks with one blank line. The native document keeps
/// that line as its own row so the source round-trips byte for byte, but a
/// full empty row reads as an extra line break. The first blank row after
/// content — and the trailing blank row before content when at least one
/// visible blank row remains above it — are therefore drawn as paragraph
/// spacing instead. Further blank rows keep their full height, so deliberate
/// extra space stays visible.
///
/// This is presentation only: text storage, selection and Markdown export
/// never depend on it.
enum MacBlankSeparator {
    /// The drawn height of the blank row starting at `location`, or nil when
    /// that row keeps its ordinary height.
    static func collapsedHeight(_ text: NSAttributedString, row location: Int) -> CGFloat? {
        guard location > 0, location < text.length else { return nil }
        let raw = text.string as NSString
        guard isPlainBlankRow(text, raw: raw, at: location) else { return nil }
        // Cards draw their frame beyond their glyphs; keep their full gap.
        let previous = raw.paragraphRange(for: NSRange(location: location - 1, length: 0))
        if isCard(text.attributes(at: previous.location, effectiveRange: nil)) { return nil }
        if location + 1 < text.length, isCard(text.attributes(at: location + 1, effectiveRange: nil)) { return nil }
        guard isLeadingSeparator(text, raw: raw, row: location) || isTrailingSeparator(text, raw: raw, row: location) else { return nil }
        // One height everywhere, so turning the next line into a heading or
        // list while typing never moves it. Headings add their own spacing.
        let attrs = text.attributes(at: location, effectiveRange: nil)
        let font = attrs[.font] as? NSFont ?? MacMarkdown.font("")
        return (font.pointSize * CGFloat(max(0.5, MacTypography.current.paragraphSpacing))).rounded()
    }

    static func isPlainBlankRow(_ text: NSAttributedString, raw: NSString, at location: Int) -> Bool {
        guard location >= 0, location < raw.length, raw.character(at: location) == 10,
              raw.paragraphRange(for: NSRange(location: location, length: 0)) == NSRange(location: location, length: 1) else { return false }
        return ownsSpacing(text.attributes(at: location, effectiveRange: nil))
    }

    /// True when `location` is the trailing blank separator immediately before
    /// a content row, with a visible (non-leading) blank row above it.
    static func isTrailingSeparator(_ text: NSAttributedString, row location: Int) -> Bool {
        let raw = text.string as NSString
        guard location > 0, location < raw.length, isPlainBlankRow(text, raw: raw, at: location) else { return false }
        let previous = raw.paragraphRange(for: NSRange(location: location - 1, length: 0))
        if isCard(text.attributes(at: previous.location, effectiveRange: nil)) { return false }
        if location + 1 < raw.length, isCard(text.attributes(at: location + 1, effectiveRange: nil)) { return false }
        return isTrailingSeparator(text, raw: raw, row: location)
    }

    private static func isLeadingSeparator(_ text: NSAttributedString, raw: NSString, row location: Int) -> Bool {
        guard location > 0 else { return false }
        let previous = raw.paragraphRange(for: NSRange(location: location - 1, length: 0))
        let before = text.attributes(at: previous.location, effectiveRange: nil)
        return (hasContent(raw.substring(with: previous)) || before[.macEmptyParagraph] as? Bool == true) && !isCard(before)
    }

    private static func isTrailingSeparator(_ text: NSAttributedString, raw: NSString, row location: Int) -> Bool {
        guard location > 0, location + 1 < raw.length else { return false }
        let previous = raw.paragraphRange(for: NSRange(location: location - 1, length: 0))
        guard isPlainBlankRow(text, raw: raw, at: previous.location),
              !isLeadingSeparator(text, raw: raw, row: previous.location) else { return false }
        let next = raw.paragraphRange(for: NSRange(location: location + 1, length: 0))
        let after = text.attributes(at: next.location, effectiveRange: nil)
        return (hasContent(raw.substring(with: next)) || after[.macEmptyParagraph] as? Bool == true) && !isCard(after)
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
