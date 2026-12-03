using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Editor;

namespace Zerus.App.Links;

/// <summary>
/// The window's File and Edit commands on the open external file
/// (MacWorkspace <c>saveFocusedDocument</c>, MacNoteFind): Ctrl+S saves it
/// to its original and Ctrl+Shift+F finds in it. Print stays unavailable
/// here, as on the Mac (<c>canPrintCurrentNote</c> excludes External Notes).
/// </summary>
internal sealed partial class ExternalNotesView
{
    private Grid? _editorHost;
    private NoteFindBar? _findBar;
    private NoteSession? _shownSession;

    private NoteFindBar FindBar => _findBar ??= CreateFindBar();

    private NoteFindBar CreateFindBar()
    {
        var bar = new NoteFindBar(_editor);
        bar.Notice += (_, message) => _status.Text = message;
        return bar;
    }

    /// <summary>The find bar above the editor; the editor fills the rest.</summary>
    private Grid EditorHost
    {
        get
        {
            if (_editorHost is not null) return _editorHost;
            _editorHost = new Grid();
            _editorHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _editorHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _editorHost.Children.Add(FindBar);
            if (_editor.Parent is Panel parent) parent.Children.Remove(_editor);
            Grid.SetRow(_editor, 1);
            _editorHost.Children.Add(_editor);
            return _editorHost;
        }
    }

    /// <summary>The open external file's session, if any.</summary>
    internal NoteSession? OpenSession => _session;

    /// <summary>Ctrl+S: saves the open file to its original. False when no file is open.</summary>
    internal async Task<bool> SaveFocusedAsync()
    {
        if (_session is not { } session) return false;
        await session.SaveAsync();
        return true;
    }

    /// <summary>Ctrl+Shift+F (and the toolbar's Find): false when no file is open.</summary>
    internal bool OpenFind(string? query = null)
    {
        if (_session is null) return false;
        FindBar.Open(query);
        return true;
    }

    /// <summary>F3 / Shift+F3.</summary>
    internal bool StepFind(int step)
    {
        if (_session is null) return false;
        FindBar.Step(step);
        return true;
    }

    /// <summary>The find bar's state, for automation checks.</summary>
    internal (bool Open, string Query, string Results) FindState => (_findBar?.IsOpen == true, _findBar?.Query ?? string.Empty, _findBar?.Results ?? string.Empty);
}
