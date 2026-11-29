import Foundation

/// The shortcuts at the top of the sidebar. All Notes is always shown; every
/// other item can be hidden per Mac. Hidden items stay reachable through
/// their keyboard shortcuts, links and tabs.
enum MacSidebarItem: String, CaseIterable, Identifiable {
    case search = "Search", allNotes = "All Notes", tasks = "Tasks", links = "Links", files = "Files", externalNotes = "External Notes"
    static let key = "zerus.mac.hiddenSidebarItems"
    static let navigation: [MacSidebarItem] = [.allNotes, .tasks, .links, .files, .externalNotes]
    var id: String { rawValue }
    var icon: String {
        switch self {
        case .search: "magnifyingglass"
        case .allNotes: "doc.text"
        case .tasks: "checkmark.square"
        case .links: "link"
        case .files: "doc.on.doc"
        case .externalNotes: "arrow.up.right.square"
        }
    }
    var hideable: Bool { self != .allNotes }

    /// Decodes the stored comma-separated list, ignoring unknown and mandatory items.
    static func hidden(_ stored: String) -> Set<MacSidebarItem> {
        Set(stored.split(separator: ",").compactMap { MacSidebarItem(rawValue: String($0)) }.filter(\.hideable))
    }
    static func encode(_ hidden: Set<MacSidebarItem>) -> String {
        allCases.filter { hidden.contains($0) && $0.hideable }.map(\.rawValue).joined(separator: ",")
    }
    static func toggled(_ item: MacSidebarItem, visible: Bool, in stored: String) -> String {
        var set = hidden(stored)
        if visible { set.remove(item) } else if item.hideable { set.insert(item) }
        return encode(set)
    }
}
