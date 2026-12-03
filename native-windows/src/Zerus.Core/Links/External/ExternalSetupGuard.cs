using Zerus.Core.Links.Files;

namespace Zerus.Core.Links.External;

/// <summary>
/// <c>MacAgentExternalDrafts</c> for CLI setup (native-macos/Sources/MacAgentExternalDrafts.swift,
/// used by <c>MacWorkspace.cliSetupHeld</c> and <c>applyCLIMetadata</c>): an
/// External Notes file that is the vault's own file must not have unsaved
/// edits, open or as a recovery draft, while setup rewrites notes.
/// <para>Windows has no bookmarks or file identities: a file is related when
/// its canonical path is inside the vault; an entry whose file is missing
/// (moved or replaced) stays protected, like a Mac entry whose bookmark no
/// longer resolves.</para>
/// </summary>
public static class ExternalSetupGuard
{
    public const string CliAction = "CLI metadata changes";

    /// <summary><c>related(_:root:identity:paths:)</c>.</summary>
    public static bool Related(string file, string root)
    {
        try
        {
            var canonical = FileMappings.CanonicalPath(file);
            var vault = Path.TrimEndingDirectorySeparator(FileMappings.CanonicalPath(root)) + Path.DirectorySeparatorChar;
            return canonical.StartsWith(vault, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary><c>capture</c> + <c>MacAgentExternalDraftGuard.validate</c>:
    /// refuses when a related entry keeps a recovery draft with unsaved
    /// changes, or a draft that can't be read.</summary>
    public static void CheckDrafts(ExternalNotes store, string root, string action = CliAction)
    {
        ArgumentNullException.ThrowIfNull(store);
        foreach (var entry in store.Entries())
        {
            if (File.Exists(entry.Path) && !Related(entry.Path, root))
            {
                continue;
            }
            ExternalDraft? draft;
            try
            {
                draft = store.Draft(entry.Id);
            }
            catch (NoteOperationException)
            {
                throw new NoteOperationException($"The connected-file recovery draft for {entry.Name} is unreadable. Resolve it before applying {action}.");
            }
            if (draft?.HasUnsavedChanges == true)
            {
                throw new NoteOperationException($"A connected-file recovery draft exists for {entry.Name}. Save or resolve it before applying {action}.");
            }
        }
    }
}
