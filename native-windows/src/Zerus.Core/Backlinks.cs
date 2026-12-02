namespace Zerus.Core;

/// <summary>
/// Notes that link to a note (MacWorkspace.backlinks): every wiki link and
/// <c>#zerus-note:</c> link outside code in another non-trashed note whose
/// target resolves, across the whole vault, to exactly that note (heading
/// fragments included).
/// </summary>
public sealed class Backlinks
{
    // Parsed references per note path, reused while the content is unchanged.
    private readonly Dictionary<string, (string Content, List<AppleReference> References)> _sources = new(StringComparer.Ordinal);

    public List<ScannedNote> Find(IReadOnlyList<ScannedNote> notes, string path)
    {
        var apple = notes.Select(note => new AppleNote(note.Path, note.Content)).ToList();
        var target = apple.Where(note => !note.Trashed && note.Path == path).ToList();
        if (target.Count == 0)
        {
            return [];
        }
        var present = notes.Select(note => note.Path).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in _sources.Keys.Where(key => !present.Contains(key)).ToList())
        {
            _sources.Remove(stale);
        }
        var resolved = new Dictionary<string, bool>(StringComparer.Ordinal);
        var result = new List<ScannedNote>();
        for (var index = 0; index < notes.Count; index++)
        {
            var other = apple[index];
            if (other.Trashed || other.Path == path)
            {
                continue;
            }
            if (References(other).Any(reference => Matches(reference)))
            {
                result.Add(notes[index]);
            }
        }
        return result;

        bool Matches(AppleReference reference)
        {
            if (resolved.TryGetValue(reference.Target, out var known))
            {
                return known;
            }
            var matched = reference.Targets(target).Count > 0;
            if (matched)
            {
                // A title may be ambiguous or shadowed by another note's exact path.
                var candidates = reference.Targets(apple);
                matched = candidates.Count == 1 && candidates[0].Path == path;
            }
            resolved[reference.Target] = matched;
            return matched;
        }
    }

    private List<AppleReference> References(AppleNote note)
    {
        if (_sources.TryGetValue(note.Path, out var cached) && ReferenceEquals(cached.Content, note.Content))
        {
            return cached.References;
        }
        var body = note.Body;
        var references = new List<AppleReference>();
        // Links need "[" (wiki, Markdown) or "<"/":" (autolinks); plain prose has none.
        if (body.AsSpan().IndexOfAny("[<:") >= 0)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var link in MoveMarkdown.Links(body))
            {
                var reference = link.Kind switch
                {
                    MoveLinkKind.Wiki => AppleReference.FromWikilink(link.Value),
                    MoveLinkKind.Destination => AppleReference.FromUrl(link.Value),
                    _ => null,
                };
                if (reference is not null && seen.Add(reference.Target))
                {
                    references.Add(reference);
                }
            }
        }
        _sources[note.Path] = (note.Content, references);
        return references;
    }
}
