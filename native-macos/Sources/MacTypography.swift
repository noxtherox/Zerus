import AppKit

/// Note typography preferences. They are presentation only: Markdown, block
/// semantics and inline formatting never depend on them. Rendering code may
/// run off the main thread, so readers use a lock-protected snapshot that the
/// editor refreshes when the stored preferences change.
struct MacTypography: Equatable {
    enum Family: String, CaseIterable { case system, serif, rounded }
    enum Preset: String, CaseIterable {
        case compact, comfortable, spacious
        var title: String { rawValue.capitalized }
        var lineHeight: Double { switch self { case .compact: 1.3; case .comfortable: 1.5; case .spacious: 1.8 } }
        var paragraphSpacing: Double { switch self { case .compact: 0.25; case .comfortable: 0.5; case .spacious: 1 } }
    }
    static let bodySize: CGFloat = 15
    static let lineHeights = [1.2, 1.3, 1.4, 1.5, 1.6, 1.8, 2.0]
    static let paragraphSpacings = [0, 0.25, 0.5, 0.75, 1, 1.5]
    static let firstLineIndents = [0, 1, 1.5, 2]
    static let headingSpacings = [0, 0.5, 1, 1.5]

    static let keys = (family: "zerus.mac.noteFont", lineHeight: "zerus.mac.noteLineHeight", paragraphSpacing: "zerus.mac.noteParagraphSpacing",
                       justified: "zerus.mac.noteJustified", hyphenation: "zerus.mac.noteHyphenation", firstLineIndent: "zerus.mac.noteFirstLineIndent",
                       headingSpacing: "zerus.mac.noteHeadingSpacing", tightLists: "zerus.mac.noteTightLists")

    var family = Family.system
    /// Multiple of the body size, measured baseline to baseline.
    var lineHeight = 1.5
    /// Space after a paragraph, in ems of the body size.
    var paragraphSpacing = 0.5
    var justified = false
    var hyphenation = false
    /// Book-style indent of the first line of root prose paragraphs, in ems.
    var firstLineIndent = 0.0
    /// Extra space above headings, in ems.
    var headingSpacing = 0.0
    var tightLists = false

    init() {}
    init(defaults: UserDefaults) {
        let k = Self.keys
        family = Family(rawValue: defaults.string(forKey: k.family) ?? "") ?? .system
        lineHeight = Self.nearest(defaults.object(forKey: k.lineHeight) as? Double ?? lineHeight, in: Self.lineHeights)
        paragraphSpacing = Self.nearest(defaults.object(forKey: k.paragraphSpacing) as? Double ?? paragraphSpacing, in: Self.paragraphSpacings)
        justified = defaults.bool(forKey: k.justified)
        hyphenation = defaults.bool(forKey: k.hyphenation)
        firstLineIndent = Self.nearest(defaults.double(forKey: k.firstLineIndent), in: Self.firstLineIndents)
        headingSpacing = Self.nearest(defaults.double(forKey: k.headingSpacing), in: Self.headingSpacings)
        tightLists = defaults.bool(forKey: k.tightLists)
    }
    static func nearest(_ value: Double, in options: [Double]) -> Double {
        options.min { abs($0 - value) < abs($1 - value) } ?? value
    }
    var preset: Preset? { Preset.allCases.first { $0.lineHeight == lineHeight && $0.paragraphSpacing == paragraphSpacing } }

    // MARK: Snapshot

    private static let lock = NSLock()
    nonisolated(unsafe) private static var cached: MacTypography?
    static var current: MacTypography {
        lock.lock(); defer { lock.unlock() }
        if let cached { return cached }
        let value = MacTypography(defaults: .standard); cached = value; return value
    }
    /// Re-reads the stored preferences. Returns true when they changed.
    @discardableResult static func refresh() -> Bool {
        let value = MacTypography(defaults: .standard)
        lock.lock(); defer { lock.unlock() }
        guard cached != value else { return false }
        cached = value; return true
    }

    // MARK: Presentation

    func font(size: CGFloat, weight: NSFont.Weight) -> NSFont {
        let base = NSFont.systemFont(ofSize: size, weight: weight)
        let design: NSFontDescriptor.SystemDesign
        switch family { case .system: return base; case .serif: design = .serif; case .rounded: design = .rounded }
        guard let descriptor = base.fontDescriptor.withDesign(design), let font = NSFont(descriptor: descriptor, size: size) else { return base }
        return font
    }
    /// Extra leading between wrapped lines, so a line measures `lineHeight`
    /// body sizes. Headings share the body's leading, as before.
    var lineSpacing: CGFloat { max(0, Self.bodySize * CGFloat(lineHeight - 1.2)) }
    func style(heading: Bool = false, list: Bool = false, root: Bool = false) -> NSMutableParagraphStyle {
        let style = NSMutableParagraphStyle()
        style.lineSpacing = lineSpacing
        style.paragraphSpacing = heading ? max(12, Self.bodySize * CGFloat(paragraphSpacing)) : list && tightLists ? 2 : Self.bodySize * CGFloat(paragraphSpacing)
        if heading { style.paragraphSpacingBefore = Self.bodySize * CGFloat(headingSpacing) }
        if justified, !heading { style.alignment = .justified }
        if hyphenation { style.usesDefaultHyphenation = true }
        if root { style.firstLineHeadIndent = Self.bodySize * CGFloat(firstLineIndent) }
        return style
    }
}
