using Zerus.Core.Links.Files;

namespace Zerus.Core.Links;

/// <summary>What following a link in a note does (<c>MacWorkspace.follow</c>).</summary>
public enum NoteLinkAction
{
    /// <summary>A <c>zerus-attachment:</c> link to one of the current note's
    /// stored attachments: <see cref="NoteLinkResult.Value"/> is its vault-relative path.</summary>
    Attachment,
    /// <summary>An http, https, mailto or tel address to open in its app.</summary>
    Web,
    /// <summary>A <c>#heading</c> in the current note: <see cref="NoteLinkResult.Value"/> is the fragment.</summary>
    Heading,
    /// <summary>A single note (archived included, never the Trash), with an optional heading.</summary>
    Note,
    /// <summary>A non-Markdown vault file for the document preview: <see cref="NoteLinkResult.Value"/> is its full path.</summary>
    File,
    /// <summary>A plain title that names no note: offer "Create linked note?" (<see cref="NoteLinkResult.Value"/> is the title).</summary>
    OfferCreate,
    /// <summary>Nothing to open: <see cref="NoteLinkResult.Value"/> is the message to show.</summary>
    Problem,
}

public sealed record NoteLinkResult(NoteLinkAction Action, string? Value = null, ScannedNote? Note = null, string? Heading = null);

/// <summary>
/// Resolves a clicked link in the same order as <c>MacWorkspace.follow</c>
/// (native-macos/Sources/MacWorkspace.swift): stored attachments, web
/// addresses, local heading fragments, Markdown links relative to the
/// current note (<c>VaultFiles.resourceCandidates</c>), other vault files
/// (document preview), then note titles and paths over every note that is
/// not in the Trash (<c>NoteReference.targets</c>, heading fragments
/// included). Exactly one match opens; none offers to create a plain title;
/// more than one is refused.
/// </summary>
public static class NoteLinkResolver
{
    public const string NotFoundMessage = "This note link could not be found in the current vault.";
    public const string AmbiguousMessage = "This note link matches more than one note. Use a stable note link.";

    private static readonly string[] WebSchemes = ["http", "https", "mailto", "tel"];

    /// <param name="value">A Markdown destination, or a wiki link's target when <paramref name="isWiki"/>.</param>
    /// <param name="currentPath">The vault-relative path of the note holding the link (relative links and attachments).</param>
    /// <param name="currentContent">That note's content (its <c>zerus-attachments</c>).</param>
    /// <param name="notes">Every scanned note; Trash is skipped here.</param>
    public static NoteLinkResult Resolve(string value, bool isWiki, string? currentPath, string? currentContent, string? root, IReadOnlyList<ScannedNote> notes)
    {
        AppleReference reference;
        if (isWiki)
        {
            var target = AppleText.TrimWhitespace(value);
            // [[#Heading]] names a heading of the open note.
            if (target.StartsWith('#'))
            {
                return target.Length > 1 ? new NoteLinkResult(NoteLinkAction.Heading, target[1..]) : new NoteLinkResult(NoteLinkAction.Problem, NotFoundMessage);
            }
            reference = new AppleReference(target, target, false);
        }
        else
        {
            if (value.StartsWith("zerus-attachment:", StringComparison.Ordinal) && currentPath is not null && currentContent is not null
                && FileAttachment.All(currentContent).FirstOrDefault(item => item.Id == value["zerus-attachment:".Length..]) is { } attachment)
            {
                return new NoteLinkResult(NoteLinkAction.Attachment, attachment.Path);
            }
            if (Scheme(value) is { } scheme && WebSchemes.Contains(scheme.ToLowerInvariant()))
            {
                return new NoteLinkResult(NoteLinkAction.Web, value);
            }
            var parsed = AppleReference.FromUrl(value);
            reference = parsed ?? new AppleReference(value, value, false);
            if (parsed is null && value.StartsWith('#'))
            {
                return new NoteLinkResult(NoteLinkAction.Heading, Decode(value[1..]));
            }
            if (parsed is null && Scheme(value) is null && root is not null && currentPath is not null)
            {
                var candidates = VaultFiles.ResourceCandidates(value, currentPath, root);
                // Markdown moves write explicit relative URLs: resolve them from the
                // current note before title/path aliases elsewhere in the vault.
                foreach (var candidate in candidates)
                {
                    var note = notes.FirstOrDefault(note => !NoteOperations.IsTrashed(note.Path) && string.Equals(FullPath(root, note.Path), candidate, StringComparison.OrdinalIgnoreCase));
                    if (note is not null)
                    {
                        return new NoteLinkResult(NoteLinkAction.Note, Note: note, Heading: Fragment(value));
                    }
                }
                if (candidates.FirstOrDefault(File.Exists) is { } file
                    && !(Path.GetExtension(file).Equals(".md", StringComparison.OrdinalIgnoreCase) || Path.GetExtension(file).Equals(".markdown", StringComparison.OrdinalIgnoreCase)))
                {
                    return new NoteLinkResult(NoteLinkAction.File, file);
                }
            }
        }
        var (matches, heading) = Targets(reference, notes);
        if (matches.Count == 1)
        {
            return new NoteLinkResult(NoteLinkAction.Note, Note: matches[0], Heading: heading);
        }
        if (matches.Count == 0 && !reference.Target.StartsWith("zerus:", StringComparison.Ordinal) && reference.Target.IndexOfAny(['/', '\\', '#']) < 0
            && NoteOperations.CleanTitle(reference.Target) is not null && root is not null)
        {
            return new NoteLinkResult(NoteLinkAction.OfferCreate, reference.Target);
        }
        return new NoteLinkResult(NoteLinkAction.Problem, matches.Count == 0 ? NotFoundMessage : AmbiguousMessage);
    }

    /// <summary>The one note a wiki-style target names (title, path, stable
    /// id, with heading fragments), or null when none or several do. Used by
    /// hover previews.</summary>
    public static ScannedNote? Unique(string target, IReadOnlyList<ScannedNote> notes)
    {
        var (matches, _) = Targets(new AppleReference(AppleText.TrimWhitespace(target), target, false), notes);
        return matches.Count == 1 ? matches[0] : null;
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScannedNote, AppleNote> Parsed = new();

    /// <summary><c>MacCollectionViews.relationTitle</c>: the title of the
    /// first note a relation value names (no heading fragments, Trash
    /// skipped), else its explicit label, else "Unavailable note".</summary>
    public static string RelationTitle(string text, IReadOnlyList<ScannedNote> notes)
    {
        if (AppleReference.FromWikilink("[[" + text + "]]") is not { } reference)
        {
            return "Unavailable note";
        }
        // Cards resolve many values over the same notes: parse each note once.
        var found = reference.Targets(notes.Select(note => Parsed.GetValue(note, item => new AppleNote(item.Path, item.Content))).ToList(), headingFragments: false);
        return found.Count > 0 ? found[0].Title : reference.ExplicitLabel ? reference.Label : "Unavailable note";
    }

    private static (List<ScannedNote> Notes, string? Heading) Targets(AppleReference reference, IReadOnlyList<ScannedNote> notes)
    {
        var apple = new List<AppleNote>(notes.Count);
        var owners = new Dictionary<AppleNote, ScannedNote>(ReferenceEqualityComparer.Instance);
        foreach (var note in notes)
        {
            var candidate = new AppleNote(note.Path, note.Content);
            apple.Add(candidate);
            owners[candidate] = note;
        }
        var found = reference.Targets(apple);
        var heading = found.Count == 1 ? reference.Heading(found[0]) : null;
        return (found.Select(note => owners[note]).ToList(), heading);
    }

    /// <summary>A URL scheme (RFC 3986: a letter, then letters, digits, + - .), or null.</summary>
    private static string? Scheme(string value)
    {
        var colon = value.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !char.IsAsciiLetter(value[0])) return null;
        var scheme = value[..colon];
        return scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '-' or '.') ? scheme : null;
    }

    /// <summary><c>URLComponents.fragment</c>: the decoded text after '#', or null when empty or absent.</summary>
    private static string? Fragment(string value)
    {
        var hash = value.IndexOf('#', StringComparison.Ordinal);
        return hash < 0 || hash == value.Length - 1 ? null : Decode(value[(hash + 1)..]);
    }

    private static string Decode(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch (UriFormatException)
        {
            return value;
        }
    }

    private static string? FullPath(string root, string relative)
    {
        try
        {
            return Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }
}
