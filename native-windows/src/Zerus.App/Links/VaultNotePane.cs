using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;
using Zerus.Core;

namespace Zerus.App.Links;

/// <summary>
/// A vault note open in its own <see cref="NoteEditor"/> inside the Links
/// and Files views: autosave with conflict detection like the main editor,
/// a save status line, and the retained-text bar (MacRetainedNoteBanner:
/// Export text…, then Use saved version; there is no overwrite).
/// </summary>
internal sealed partial class VaultNotePane : UserControl
{
    private readonly string _root;
    private readonly TextBlock _status = new() { Style = LinkUi.Style("CaptionTextBlockStyle"), Opacity = 0.6, VerticalAlignment = VerticalAlignment.Center };
    private readonly InfoBar _conflict = new() { Severity = InfoBarSeverity.Warning, IsClosable = false, Title = "Changed outside Zerus", Margin = new Thickness(16, 0, 16, 8) };
    private int _version;

    public VaultNotePane(string root)
    {
        _root = root;
        var export = LinkUi.Button("Export text…", () => LinkUi.Fire(ExportAsync()));
        _useSaved = LinkUi.Button("Use saved version", () => LinkUi.Fire(UseSavedAsync()));
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 0, 0, 12) };
        actions.Children.Add(export);
        actions.Children.Add(_useSaved);
        _conflict.Content = actions;
        // The window follows it like the main editor's links (MainWindow.LinkFollow.cs).
        Editor.LinkInvoked += (_, link) => LinkInvoked?.Invoke(this, link);
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        var top = new StackPanel();
        var statusRow = new Grid { Padding = new Thickness(20, 4, 16, 2) };
        statusRow.Children.Add(_status);
        _status.HorizontalAlignment = HorizontalAlignment.Right;
        top.Children.Add(statusRow);
        top.Children.Add(_conflict);
        FindBar = new NoteFindBar(Editor);
        FindBar.Notice += (_, message) => _status.Text = message;
        top.Children.Add(FindBar);
        layout.Children.Add(top);
        Grid.SetRow(Editor, 1);
        layout.Children.Add(Editor);
        Content = layout;
    }

    public NoteEditor Editor { get; } = new();

    /// <summary>Find and replace in this note (Ctrl+Shift+F, the toolbar's Find).</summary>
    internal NoteFindBar FindBar { get; }

    public NoteSession? Session { get; private set; }

    /// <summary>A link was clicked: the window follows it (MacWorkspace.follow).</summary>
    public event EventHandler<(string Target, bool IsWiki)>? LinkInvoked;

    /// <summary>Raised after each successful save with the new text.</summary>
    public event EventHandler<ScannedNote>? Saved;

    /// <summary>Saves the open note, then opens <paramref name="relativePath"/> (or nothing).</summary>
    public async Task<bool> OpenAsync(string? relativePath)
    {
        var version = ++_version;
        await CloseAsync();
        if (version != _version || relativePath is null) return false;
        NoteSession session;
        try
        {
            session = await NoteSession.OpenAsync(_root, relativePath, DispatcherQueue, MainWindow.DraftOwnerFor(XamlRoot));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            _status.Text = "Couldn't open: " + error.Message;
            return false;
        }
        if (version != _version)
        {
            session.Dispose();
            return false;
        }
        Session = session;
        session.StateChanged += (_, _) => UpdateStatus();
        session.Saved += (_, note) => Saved?.Invoke(this, note);
        FindBar.Close();
        Editor.Load(session);
        UpdateStatus();
        return true;
    }

    /// <summary>Saves and closes the note; returns an error message when the edits could not be saved.</summary>
    public async Task<string?> CloseAsync()
    {
        if (Session is not { } session) return null;
        Session = null;
        Editor.Load(null);
        await session.SaveAsync();
        var failure = session.State is SaveState.Conflict or SaveState.Failed ? $"Changes to {session.RelativePath} were not saved. {session.LastError}" : null;
        session.Dispose();
        _conflict.IsOpen = false;
        _status.Text = string.Empty;
        return failure;
    }

    /// <summary>Saves pending edits now (before an operation that rewrites the note).</summary>
    public async Task<bool> SaveAsync()
    {
        if (Session is not { } session) return true;
        await session.SaveAsync();
        return session.State is SaveState.Saved;
    }

    /// <summary>Re-reads the note after it changed on disk (operation or outside edit).</summary>
    public async Task ReloadAsync()
    {
        if (Session is not { } session) return;
        try
        {
            await session.ReloadAsync();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.DecoderFallbackException)
        {
            _status.Text = "Couldn't reload: " + error.Message;
            return;
        }
        Editor.Reload();
        UpdateStatus();
    }

    private readonly Button _useSaved;

    private async Task ExportAsync()
    {
        if (Session is not { } session || XamlRoot is null) return;
        try
        {
            await RetainedExport.ExportAsync(XamlRoot.ContentIslandEnvironment.AppWindowId, session, _root);
        }
        catch (IOException error)
        {
            _conflict.Message = error.Message;
        }
        UpdateStatus();
    }

    /// <summary>Use saved version: only after the retained text was exported.</summary>
    private async Task UseSavedAsync()
    {
        if (Session is not { RetainedExportReady: true } session) return;
        session.DiscardRetained();
        await ReloadAsync();
    }

    private void UpdateStatus()
    {
        if (Session is not { } session) return;
        _status.Text = session.State switch
        {
            SaveState.Saved => "Saved",
            SaveState.Pending when session.RecoveredUnsaved => "Recovered draft — Save to keep",
            SaveState.Pending => "Edited",
            SaveState.Saving => "Saving…",
            SaveState.Conflict => "Not saved",
            _ => "Couldn't save – retrying",
        };
        _conflict.IsOpen = session.State == SaveState.Conflict;
        var ready = session.RetainedExportReady;
        _conflict.Message = (session.LastError ?? string.Empty) + " " + (ready ? "Your current text was exported." : "Export a copy before leaving this retained text.");
        _useSaved.IsEnabled = ready;
        _useSaved.Visibility = session.DiskChange == NoteDiskChange.Unavailable ? Visibility.Collapsed : Visibility.Visible;
    }
}
