using System.Text.RegularExpressions;
using Zerus.Core.History;
using Zerus.Core.Links.Files;

namespace Zerus.Core.Properties;

/// <summary>A file the Attachments section lists: a local link or image in
/// the body, or a file note's kept backup (<c>zerus-attachments</c>).</summary>
public sealed record InspectorAttachment(string Name, string Reference, bool Backup);

/// <summary>The Revisions card (MacInspectorRevisionCard): the current
/// deliberate revision, its date and the number of live revisions.</summary>
public sealed record InspectorRevisions(int? CurrentNumber, DateTimeOffset? Date, int Count, string? Issue);

/// <summary>Read-only data for the inspector's Revisions and Attachments sections.</summary>
public static partial class InspectorData
{
    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*:")]
    private static partial Regex SchemePattern();

    /// <summary><c>MarkdownResources.localReferences(in:)</c>: inline
    /// destinations (and HTML images) in the body that point at local files,
    /// Markdown notes excluded unless they are images; sorted, unique.</summary>
    public static List<string> LocalReferences(string body)
    {
        var references = new SortedSet<string>(StringComparer.Ordinal);
        List<MoveLink> links;
        try
        {
            links = MoveMarkdown.Links(body);
        }
        catch (Exception error) when (error is NoteOperationException or InvalidOperationException or ArgumentException)
        {
            return [];
        }
        foreach (var link in links)
        {
            if (link.Kind == MoveLinkKind.Wiki || (link.Kind == MoveLinkKind.Html && !link.Image)) continue;
            var value = link.Value;
            if (value.Length == 0 || SchemePattern().IsMatch(value)) continue;
            var cut = value.IndexOfAny(['?', '#']);
            var path = AppleText.PercentDecode(cut < 0 ? value : value[..cut]) ?? (cut < 0 ? value : value[..cut]);
            if (path.Length == 0 || path.StartsWith('/')) continue;
            var extension = AppleText.PathExtension(path).ToLowerInvariant();
            if (!link.Image && extension is "md" or "markdown") continue;
            references.Add(value);
        }
        return references.ToList();
    }

    /// <summary>Attachments of a note (<c>currentResources</c> plus file-note backups).</summary>
    public static List<InspectorAttachment> Attachments(string content)
    {
        var note = new AppleNote("note.md", content);
        var result = LocalReferences(note.Body)
            .Select(reference => new InspectorAttachment(Path.GetFileName(Uri.UnescapeDataString(reference.Split('?', '#')[0])), reference, false))
            .ToList();
        result.AddRange(FileAttachment.All(content).Select(item => new InspectorAttachment(item.Name, item.Path, true)));
        return result;
    }

    /// <summary>The Relations section (MacWorkspaceView <c>relationsContent</c>):
    /// visible relation definitions of the note's folder chain with their
    /// stored values, each resolved like <c>NoteReference.targets</c>.</summary>
    public static List<(FolderProperty Definition, List<RelationTarget> Targets)> Relations(string root, string notePath, string content, IReadOnlyList<ScannedNote> notes)
    {
        var file = SchemaSnapshot.Full(root, SchemaJson.Path);
        var schema = File.Exists(file) ? SchemaJson.Parse(VaultFiles.ReadText(file)) : null;
        var relations = SchemaSnapshot.EffectiveOf(schema, notePath).Where(item => !item.Hidden && item.Type == PropertyType.Relation).ToList();
        var result = new List<(FolderProperty, List<RelationTarget>)>();
        if (relations.Count == 0)
        {
            return result;
        }
        var frontmatter = new AppleFrontmatter(content);
        List<AppleNote>? candidates = null;
        foreach (var definition in relations)
        {
            var values = frontmatter.Entry(definition.Name)?.Value is { } value ? SchemaMaintenance.Selections(value) : [];
            var targets = new List<RelationTarget>();
            foreach (var text in values)
            {
                candidates ??= notes.Select(note => new AppleNote(note.Path, note.Content)).ToList();
                var reference = AppleReference.FromWikilink("[[" + text + "]]");
                var found = reference?.Targets(candidates) ?? [];
                var target = found.Count == 1 ? found[0] : null;
                var title = target?.Title ?? (reference is { ExplicitLabel: true } ? reference.Label : text);
                targets.Add(new RelationTarget(text, title, target?.Path, target is null ? null : AppleText.Folder(target.Path)));
            }
            result.Add((definition, targets));
        }
        return result;
    }

    /// <summary>Summary of the note's deliberate revisions (<c>.zerus/revisions</c>).</summary>
    public static InspectorRevisions Revisions(string root, string notePath, string content)
    {
        var entries = HistoryRevisions.Load(root, new AppleNote(notePath, content), out var issue);
        var current = entries.Find(entry => entry.Current);
        return new InspectorRevisions(current?.Number, current?.Date, entries.Count, issue);
    }

    /// <summary>Why the note's automatic history can't be read (the Mac's
    /// <c>historyIssue</c>: a failed <c>historySnapshot</c>), else null. A note
    /// without a <c>zerus-id</c> simply has no history, which is no issue.</summary>
    public static string? HistoryIssue(string root, string notePath)
    {
        try
        {
            _ = HistoryFiles.State(root, notePath);
            return null;
        }
        catch (Exception error) when (error is HistoryException or IOException or UnauthorizedAccessException)
        {
            return error.Message;
        }
    }
}
