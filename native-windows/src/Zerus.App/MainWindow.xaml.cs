using System.Collections.ObjectModel;
using System.Globalization;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Zerus.App.Models;
using Zerus.Core;

namespace Zerus.App;

[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1001", Justification = "Windows are not disposable; the token source is disposed when replaced and when the window closes.")]
public sealed partial class MainWindow : Window
{
    private readonly AppSettings _settings = AppSettings.Load();
    private VaultLibrary? _library;
    private CancellationTokenSource? _loading;

    public MainWindow(string? vaultPath = null)
    {
        InitializeComponent();
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "Assets", "Zerus.ico"));
        AppWindow.Resize(new Windows.Graphics.SizeInt32(1280, 820));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = 900;
            presenter.PreferredMinimumHeight = 560;
        }

        Closed += (_, _) => _loading?.Dispose();

        if ((vaultPath is not null && Directory.Exists(vaultPath) ? Path.GetFullPath(vaultPath) : _settings.StartupVault()) is { } startup)
        {
            _ = OpenVaultAsync(startup);
        }
    }

    private async void OpenVault_Click(object sender, RoutedEventArgs e)
    {
        var picker = new Microsoft.Windows.Storage.Pickers.FolderPicker(AppWindow.Id);
        var result = await picker.PickSingleFolderAsync();
        if (result is not null)
        {
            await OpenVaultAsync(result.Path);
        }
    }

    private async Task OpenVaultAsync(string root)
    {
        if (_loading is { } previous)
        {
            await previous.CancelAsync();
            previous.Dispose();
        }
        var loading = _loading = new CancellationTokenSource();
        SetLoading(true);
        try
        {
            var library = await VaultLibrary.LoadAsync(root, loading.Token);
            if (!ReferenceEquals(loading, _loading))
            {
                return;
            }
            _library = library;
            _settings.LastVaultPath = root;
            _settings.Save();
            ShowLibrary(library);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            App.Log(error);
            ShowStatus(InfoBarSeverity.Error, "Couldn't open this vault", error.Message);
            if (_library is null)
            {
                SetLoading(false);
            }
        }
    }

    private void SetLoading(bool loading)
    {
        Loading.IsActive = loading;
        WelcomeOpen.IsEnabled = !loading;
        if (loading && _library is null)
        {
            Welcome.Visibility = Visibility.Visible;
        }
    }

    private void ShowLibrary(VaultLibrary library)
    {
        SetLoading(false);
        Welcome.Visibility = Visibility.Collapsed;
        Workspace.Visibility = Visibility.Visible;
        VaultName.Text = library.Name;
        TitleVaultName.Text = library.Name;
        Title = $"{library.Name} – Zerus";
        // A fresh collection per change resets the list once instead of per item.
        FolderList.ItemsSource = new ObservableCollection<FolderItem>(library.Folders);
        FolderList.SelectedIndex = 0;
        if (library.Unreadable.Count > 0)
        {
            ShowStatus(
                InfoBarSeverity.Warning,
                $"{library.Unreadable.Count} note(s) couldn't be read",
                "They aren't valid UTF-8 text and were left untouched: " + string.Join(", ", library.Unreadable.Take(3)));
        }
        else
        {
            Status.IsOpen = false;
        }
    }

    private void RefreshNotes()
    {
        if (_library is null)
        {
            return;
        }
        var notes = new ObservableCollection<NoteItem>(_library.Filter(FolderList.SelectedItem as FolderItem, SearchBox.Text));
        NoteList.ItemsSource = notes;
        NoteCount.Text = notes.Count == 1 ? "1 note" : string.Create(CultureInfo.CurrentCulture, $"{notes.Count} notes");
        if (notes.Count > 0)
        {
            NoteList.SelectedIndex = 0;
        }
        else
        {
            ShowNote(null);
        }
    }

    private void FolderList_SelectionChanged(object sender, SelectionChangedEventArgs e) => RefreshNotes();

    private void SearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            RefreshNotes();
        }
    }

    private void NoteList_SelectionChanged(object sender, SelectionChangedEventArgs e) =>
        ShowNote((NoteList.SelectedItem as NoteItem)?.Note);

    private void ShowNote(ScannedNote? note)
    {
        NoteScroller.Visibility = note is null ? Visibility.Collapsed : Visibility.Visible;
        NoSelection.Visibility = note is null ? Visibility.Visible : Visibility.Collapsed;
        if (note is null)
        {
            return;
        }
        NoteTitle.Text = note.Title;
        var updated = DateTimeOffset.FromUnixTimeMilliseconds(note.UpdatedAtMs).ToLocalTime();
        NoteMeta.Text = $"{note.Path} · Edited {updated.ToString("g", CultureInfo.CurrentCulture)}";
        NoteBody.Text = BodyWithoutTitle(note);
        NoteScroller.ChangeView(null, 0, null, disableAnimation: true);
    }

    /// <summary>The body as plain source text, minus a leading heading that
    /// repeats the title shown above it.</summary>
    private static string BodyWithoutTitle(ScannedNote note)
    {
        var body = Frontmatter.NoteBody(note.Content).TrimStart('﻿').TrimStart('\r', '\n');
        var end = body.IndexOf('\n', StringComparison.Ordinal);
        var first = (end < 0 ? body : body[..end]).Trim();
        return first.StartsWith('#') && first.TrimStart('#').Trim() == note.Title
            ? (end < 0 ? string.Empty : body[(end + 1)..].TrimStart('\r', '\n'))
            : body;
    }

    private void ShowStatus(InfoBarSeverity severity, string title, string message)
    {
        Status.Severity = severity;
        Status.Title = title;
        Status.Message = message;
        Status.IsOpen = true;
    }
}
