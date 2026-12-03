using Microsoft.UI.Xaml;
using Zerus.App.Editor;
using Zerus.App.Links;

namespace Zerus.App;

/// <summary>
/// Save (Ctrl+S), Find in Note (Ctrl+Shift+F, F3) and Print (Ctrl+P) act on
/// the document the window shows (MacWorkspace <c>saveFocusedDocument</c>,
/// MacNoteFind, <c>canPrintCurrentNote</c>): the open external file in
/// External Notes, else the editor's note (Links and Files notes open there too).
/// Print is unavailable in External Notes, Tasks and folder layouts, as on
/// the Mac, instead of printing the hidden editor note.
/// </summary>
public sealed partial class MainWindow
{
    /// <summary>The External Notes view on screen, if any.</summary>
    private FrameworkElement? ShownSpecialView =>
        ShownSearchExternal ?? (SpecialHost.Visibility == Visibility.Visible ? SpecialHost.Content as FrameworkElement : null);

    /// <summary>The note list and editor are hidden behind another view.</summary>
    private bool EditorHidden =>
        ShownSpecialView is not null || TasksHost.Visibility == Visibility.Visible || CollectionHost.Visibility == Visibility.Visible;

    /// <summary>Ctrl+S (<c>saveFocusedDocument</c>).</summary>
    private async Task SaveFocusedDocumentAsync()
    {
        if (ShownSpecialView is ExternalNotesView external)
        {
            await external.SaveFocusedAsync();
            return;
        }
        if (_session is { } session) await session.SaveAsync();
    }

    /// <summary>Ctrl+Shift+F in another view's editor; true when handled there.</summary>
    private bool OpenShownFind(string? query = null)
    {
        if (ShownSpecialView is ExternalNotesView external)
        {
            external.OpenFind(query);
            return true;
        }
        return EditorHidden;
    }

    /// <summary>F3 / Shift+F3 in another view's editor; true when handled there.</summary>
    private bool StepShownFind(int step)
    {
        if (ShownSpecialView is ExternalNotesView external)
        {
            external.StepFind(step);
            return true;
        }
        return EditorHidden;
    }

    /// <summary>The note Print… acts on, or null when printing is unavailable.</summary>
    private NoteSession? PrintableSession =>
        EditorHidden ? null
        : _session;

    /// <summary>Ctrl+P (<c>presentPrint</c>).</summary>
    private async Task PrintFocusedDocumentAsync()
    {
        if (PrintableSession is { } session) await ExportAsync(session, null, false);
    }

    /// <summary>UI tests: <c>ZERUS_TEST_FILE_COMMANDS=save|find:&lt;text&gt;|next|print|wait:&lt;seconds&gt;|…</c>
    /// runs Ctrl+S, Ctrl+Shift+F (with a query), F3 and Ctrl+P through the
    /// same handlers once the vault is shown, since shortcuts can't be pressed
    /// without synthesizing input. With <c>ZERUS_TEST_FILE_COMMANDS_REPORT=&lt;file&gt;</c>
    /// each command appends the document it acted on and the find state.</summary>
    private void RunTestFileCommands()
    {
        if (!App.Automation || Environment.GetEnvironmentVariable("ZERUS_TEST_FILE_COMMANDS") is not { Length: > 0 } request) return;
        var report = Environment.GetEnvironmentVariable("ZERUS_TEST_FILE_COMMANDS_REPORT");
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Normal, async () =>
        {
            foreach (var command in request.Split('|', StringSplitOptions.RemoveEmptyEntries))
            {
                var target = ShownSpecialView is ExternalNotesView { OpenSession: { } external } ? "external:" + external.RelativePath
                    : EditorHidden ? "hidden"
                    : _session is { } main ? "editor:" + main.RelativePath : "none";
                string detail;
                if (command.StartsWith("wait:", StringComparison.Ordinal) && double.TryParse(command[5..], System.Globalization.CultureInfo.InvariantCulture, out var seconds))
                {
                    await Task.Delay(TimeSpan.FromSeconds(seconds));
                    continue;
                }
                if (command == "save")
                {
                    await SaveFocusedDocumentAsync();
                    detail = "saved";
                }
                else if (command.StartsWith("find:", StringComparison.Ordinal))
                {
                    if (!OpenShownFind(command[5..]))
                    {
                        OpenFind();
                        FindBox.Text = command[5..];
                    }
                    detail = FindDescription();
                }
                else if (command == "next")
                {
                    if (!StepShownFind(1)) StepMatch(1);
                    detail = FindDescription();
                }
                else if (command == "print")
                {
                    var printable = PrintableSession;
                    try
                    {
                        await PrintFocusedDocumentAsync();
                        detail = printable is null ? "print unavailable" : "print requested " + printable.RelativePath;
                    }
                    catch (Exception error)
                    {
                        // A failing command reports instead of ending the test run.
                        detail = "print failed " + error;
                    }
                }
                else
                {
                    detail = "unknown";
                }
                if (report is { Length: > 0 })
                {
                    try
                    {
                        await File.AppendAllTextAsync(report, $"{command}\t{target}\t{detail}\n");
                    }
                    catch (IOException)
                    {
                    }
                }
            }
        });
    }

    /// <summary>UI tests: <c>ZERUS_TEST_EXPORT_FAULT=1</c> makes preparing a
    /// print fail with an unexpected exception, to check it is reported.</summary>
    private static void ThrowTestExportFault()
    {
        if (App.Automation && Environment.GetEnvironmentVariable("ZERUS_TEST_EXPORT_FAULT") == "1")
        {
            throw new InvalidOperationException("Injected print failure (ZERUS_TEST_EXPORT_FAULT).");
        }
    }

    private string FindDescription() => ShownSpecialView is ExternalNotesView external
        ? $"find open={external.FindState.Open} results={external.FindState.Results}"
        : $"find open={FindBar.Visibility == Visibility.Visible} results={FindCount.Text}";
}
