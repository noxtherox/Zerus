using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;

namespace Zerus.App.Links;

/// <summary>
/// One editor per external file across every window: the External Notes
/// view and the editor Search Everything opens over its panel each claim
/// the file they show. Another editor asked to open a claimed file focuses
/// its owner instead, so two sessions never save over each other
/// (MacExternalLibrary holds a single selected session).
/// </summary>
internal static class ExternalEditorClaims
{
    private static readonly Dictionary<Guid, ExternalNotesView> Owners = [];

    /// <summary>Claims <paramref name="id"/> for <paramref name="view"/>;
    /// false (with the current owner) when another editor has it open.</summary>
    public static bool TryClaim(Guid id, ExternalNotesView view, out ExternalNotesView? owner)
    {
        lock (Owners)
        {
            if (Owners.TryGetValue(id, out owner) && !ReferenceEquals(owner, view) && owner.OpenSession is not null) return false;
            Owners[id] = view;
            owner = view;
            return true;
        }
    }

    public static void Release(Guid id, ExternalNotesView view)
    {
        lock (Owners)
        {
            if (Owners.TryGetValue(id, out var owner) && ReferenceEquals(owner, view)) Owners.Remove(id);
        }
    }

    /// <summary>The editor that has <paramref name="id"/> open, if any.</summary>
    public static ExternalNotesView? Owner(Guid id)
    {
        lock (Owners)
        {
            return Owners.TryGetValue(id, out var owner) && owner.OpenSession is not null ? owner : null;
        }
    }
}

internal sealed partial class ExternalNotesView
{
    /// <summary>Brings this editor to the front (set by its window).</summary>
    public Action? FocusRequested { get; set; }

    /// <summary>The editor control (link following tells which editor a link came from).</summary>
    internal NoteEditor EditorControl => _editor;

    /// <summary>The open file's ID, if any.</summary>
    internal Guid? OpenId => _session is not null ? _snapshot?.Entry.Id : null;

    /// <summary>Focuses the editor that already has <paramref name="id"/>
    /// open elsewhere; true when there is one.</summary>
    private bool FocusOtherEditor(Guid id)
    {
        if (ExternalEditorClaims.Owner(id) is not { } owner || ReferenceEquals(owner, this)) return false;
        _issue.Text = OpenElsewhere;
        owner.FocusRequested?.Invoke();
        return true;
    }

    private Button DoneButton()
    {
        var done = LinkUi.Button("Done", () => DoneRequested?.Invoke(this, EventArgs.Empty), "Save and close this editor", accent: true);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(done, "ExternalEditorDone");
        return done;
    }

    /// <summary>Done: saves to the original, or keeps the text as this PC's
    /// recovery draft (<c>library.close</c> → <c>checkpoint</c>), then closes
    /// the editor. Returns the refusal when nothing could be kept; the editor
    /// stays open.</summary>
    public async Task<string?> FinishAsync()
    {
        if (await PrepareToCloseAsync() is { } refusal) return refusal;
        _issue.Text = string.Empty;
        var failure = await CloseAsync();
        RenderDetail();
        return failure;
    }
}
