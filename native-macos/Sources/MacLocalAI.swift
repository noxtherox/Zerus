import Foundation
import SwiftUI

/// The shared on-device AI controller (`native-ios/Sources/NativeLocalAI.swift`).
typealias MacLocalAI = NativeLocalAI

extension MacWorkspace: LocalAIVaultSource {
    var localAINotes: [NoteDocument] { noteSearchSources().notes }
}

/// Mac windows' AI actions, keyed by workspace. A job outlives its sheet so
/// the user can keep working while the model runs.
@MainActor @Observable final class MacLocalAIPresentation {
    static let shared = MacLocalAIPresentation()
    private(set) var jobs: [UUID: MacLocalAIJob] = [:]
    private var visible: Set<UUID> = []

    /// Replaces the window's action with `request` and shows it.
    func start(_ request: MacLocalAIRequest, in workspace: UUID) {
        jobs[workspace]?.cancel()
        let job = MacLocalAIJob(request)
        jobs[workspace] = job
        visible.insert(workspace)
        if request.kind == .summarize || request.autoRun { job.run() }
    }

    func visibleJob(_ workspace: UUID) -> MacLocalAIJob? { visible.contains(workspace) ? jobs[workspace] : nil }
    func show(_ workspace: UUID) { if jobs[workspace] != nil { visible.insert(workspace) } }
    func hide(_ workspace: UUID) { visible.remove(workspace) }

    /// Ends the window's action: cancels the model and forgets the result.
    func finish(_ workspace: UUID) {
        jobs[workspace]?.cancel()
        jobs[workspace] = nil
        visible.remove(workspace)
    }
}

/// Keeps the current vault's index in step with its notes (debounced).
struct MacLocalAIIndexing: ViewModifier {
    let store: MacWorkspace
    @State private var pending: Task<Void, Never>?
    private var ai: MacLocalAI { .shared }

    func body(content: Content) -> some View {
        content
            .onChange(of: store.notes) { schedule() }
            .onChange(of: store.root) { schedule(delay: .zero) }
            .onChange(of: ai.installed) { schedule(delay: .zero) }
            .onAppear { schedule(delay: .seconds(2)) }
    }

    private func schedule(delay: Duration = .seconds(3)) {
        pending?.cancel()
        pending = Task {
            try? await Task.sleep(for: delay)
            guard !Task.isCancelled, store.root != nil else { return }
            ai.sync(store)
        }
    }
}
