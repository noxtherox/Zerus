using Zerus.App.Editor;
using Zerus.Core.Links.External;

namespace Zerus.App.Links;

/// <summary>CLI setup checks (MacWorkspace.cliSetupHeld): a connected file
/// that belongs to the vault must not be dirty, saving or in conflict.</summary>
internal sealed partial class ExternalNotesView
{
    /// <summary>Whether the open external file is inside <paramref name="root"/>
    /// and has edits that aren't saved to it.</summary>
    internal bool HoldsCliSetup(string root) =>
        _session is { } session && _snapshot is { } snapshot && ExternalSetupGuard.Related(snapshot.Path, root)
        && (session.HasUnsavedChanges || session.State is SaveState.Saving or SaveState.Conflict or SaveState.Failed);

    /// <summary>This device's External Notes store (files, recovery drafts).</summary>
    internal static ExternalNotes DeviceStore() => new(LinkUi.ExternalDirectory);
}
