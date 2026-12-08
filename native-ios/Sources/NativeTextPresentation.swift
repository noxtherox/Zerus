import UIKit

/// Shared by writing and read-only previews. Presentation changes invalidate
/// TextKit layout without replacing attributed text or registering an edit.
class AdaptiveTextView: UITextView {
    var sourceMode = false { didSet { setNeedsLayout() } }
    private var presentationTraits: UITraitCollection?
    private var presentationWidth: CGFloat = -1
    private var presentedAttachments: [ObjectIdentifier: UInt64] = [:]
    private var tableViews: [ObjectIdentifier: TableBlockView] = [:]

    override init(frame: CGRect, textContainer: NSTextContainer?) {
        super.init(frame: frame, textContainer: textContainer)
        observePresentation()
    }
    required init?(coder: NSCoder) { super.init(coder: coder); observePresentation() }
    private func observePresentation() {
        registerForTraitChanges(UITraitCollection.systemTraitsAffectingColorAppearance +
            [NativeThemeTrait.self, UITraitPreferredContentSizeCategory.self, UITraitLegibilityWeight.self, UITraitDisplayScale.self]) {
            (view: AdaptiveTextView, _: UITraitCollection) in view.setNeedsLayout()
        }
    }
    override var bounds: CGRect {
        didSet { if abs(oldValue.width - bounds.width) > 0.5 { setNeedsLayout() } }
    }
    override var frame: CGRect {
        didSet { if abs(oldValue.width - frame.width) > 0.5 { setNeedsLayout() } }
    }
    override func layoutSubviews() {
        super.layoutSubviews()
        defer { positionTables() }
        guard !sourceMode, markedTextRange == nil, window != nil, let text = attributedText else { return }
        let width = max(140, min(700, bounds.width - textContainerInset.left - textContainerInset.right - 2 * textContainer.lineFragmentPadding))
        let traits = traitCollection
        let changed = presentationTraits.map {
            traits.hasDifferentColorAppearance(comparedTo: $0) || traits.preferredContentSizeCategory != $0.preferredContentSizeCategory ||
                traits.legibilityWeight != $0.legibilityWeight || traits.displayScale != $0.displayScale
        } ?? true
        let resized = abs(width - presentationWidth) > 0.5
        var identities: [ObjectIdentifier: UInt64] = [:]
        var refreshed = false
        traits.performAsCurrent {
            text.enumerateAttribute(.attachment, in: NSRange(location: 0, length: text.length)) { item, _, _ in
                guard let attachment = item as? AdaptiveTextAttachment else { return }
                let identity = ObjectIdentifier(attachment); identities[identity] = attachment.presentationRevision
                if changed || resized || presentedAttachments[identity] != attachment.presentationRevision {
                    attachment.refreshPresentation(width: width); refreshed = true
                }
            }
        }
        presentationTraits = traits; presentationWidth = width; presentedAttachments = identities
        if refreshed, let manager = textLayoutManager, let range = manager.textContentManager?.documentRange {
            manager.invalidateLayout(for: range)
            setNeedsLayout()
        }
    }

    /// Each table token gets a live, horizontally scrollable view placed over
    /// the space TextKit reserves for it.
    private func positionTables() {
        var retained = Set<ObjectIdentifier>()
        if !sourceMode, let text = attributedText {
            text.enumerateAttribute(.attachment, in: NSRange(location: 0, length: text.length)) { item, range, _ in
                guard let table = item as? TableAttachment,
                      let start = position(from: beginningOfDocument, offset: range.location),
                      let end = position(from: start, offset: 1), let glyph = textRange(from: start, to: end) else { return }
                let identity = ObjectIdentifier(table)
                var view = tableViews[identity]
                if view?.attachment !== table { view?.removeFromSuperview(); view = nil }
                let live = view ?? TableBlockView(attachment: table)
                if view == nil { table.register(live); tableViews[identity] = live; addSubview(live) }
                retained.insert(identity)
                let rect = firstRect(for: glyph)
                live.isHidden = rect.isEmpty || !rect.origin.x.isFinite || !rect.origin.y.isFinite
                if !live.isHidden {
                    live.frame = CGRect(x: rect.minX, y: rect.maxY - table.bounds.height, width: table.bounds.width, height: table.bounds.height)
                    live.show(convert(bounds, to: live))
                }
            }
        }
        for identity in Array(tableViews.keys) where !retained.contains(identity) {
            tableViews.removeValue(forKey: identity)?.removeFromSuperview()
        }
    }
}
