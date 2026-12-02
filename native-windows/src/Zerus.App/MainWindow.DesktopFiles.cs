using Microsoft.UI.Xaml.Controls;
using Zerus.App.Links;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

/// <summary>
/// Files opened from Explorer or the command line (macOS
/// <c>MacDesktopFileOpener</c>): they wait until this window's vault is
/// open, then a vault note opens in the editor and any other Markdown file
/// opens as an external note.
/// </summary>
public sealed partial class MainWindow
{
    private readonly List<string> _desktopFiles = [];
    private bool _drainingDesktopFiles;

    /// <summary>The vault this window shows or is opening.</summary>
    internal string? VaultRoot => _library?.Root ?? RequestedRoot;

    /// <summary>The vault this window was asked to open at creation.</summary>
    internal string? RequestedRoot { get; init; }

    internal void OpenDesktopFile(string path)
    {
        if (!_desktopFiles.Contains(path, StringComparer.OrdinalIgnoreCase))
        {
            _desktopFiles.Add(path);
        }
        if (_library is null)
        {
            if (RequestedRoot is null)
            {
                ShowStatus(InfoBarSeverity.Informational, "Open a vault",
                    _desktopFiles.Count == 1 ? "Open a vault to finish opening 1 desktop file." : $"Open a vault to finish opening {_desktopFiles.Count} desktop files.");
            }
            return;
        }
        DrainDesktopFiles();
    }

    private async void DrainDesktopFiles()
    {
        if (_library is not { } library || _drainingDesktopFiles || _desktopFiles.Count == 0) return;
        _drainingDesktopFiles = true;
        try
        {
            while (_desktopFiles.Count > 0 && ReferenceEquals(library, _library))
            {
                var file = _desktopFiles[0];
                _desktopFiles.RemoveAt(0);
                try
                {
                    await OpenDesktopFileAsync(library, file);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or NoteOperationException or ArgumentException)
                {
                    ShowStatus(InfoBarSeverity.Error, $"Couldn't open “{Path.GetFileName(file)}”", error.Message);
                }
            }
        }
        finally
        {
            _drainingDesktopFiles = false;
        }
    }

    private static bool IsMarkdown(string path) =>
        Path.GetExtension(path) is { } extension && (extension.Equals(".md", StringComparison.OrdinalIgnoreCase) || extension.Equals(".markdown", StringComparison.OrdinalIgnoreCase));

    private async Task OpenDesktopFileAsync(VaultLibrary library, string file)
    {
        if (!File.Exists(file))
        {
            throw new IOException("The file no longer exists.");
        }
        if (App.Contains(library.Root, file))
        {
            var relative = Path.GetRelativePath(library.Root, file).Replace(Path.DirectorySeparatorChar, '/');
            if (IsMarkdown(relative))
            {
                OpenVaultNoteFromView(relative);
                return;
            }
        }
        if (!IsMarkdown(file))
        {
            throw new NoteOperationException("Zerus opens Markdown files (.md, .markdown) from File Explorer.");
        }
        // Anywhere else: an external note, edited where it is.
        if ((FolderList.ItemsSource as BindableItems)?.OfType<FolderItem>().FirstOrDefault(item => item.Kind == CollectionKind.External) is { } row)
        {
            FolderList.SelectedItem = row;
        }
        else
        {
            ShowSpecialView(CollectionKind.External);
        }
        if (SpecialHost.Content is ExternalNotesView external)
        {
            await external.ConnectPathAsync(file);
        }
    }
}
