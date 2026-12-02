using System.Globalization;

namespace Zerus.Core.Collections;

/// <summary>
/// A planned Kanban card move: the note's new content, to be written by the
/// caller with the revision it was read at (for example through
/// <c>NoteHistory.SaveNote</c>). <see cref="Undo"/> computes the reverse.
/// </summary>
public sealed class BoardMove
{
    internal BoardMove(string path, string revision, string before, string after, string field, string? target, AppleValue? previous, AppleValue? next)
    {
        Path = path;
        Revision = revision;
        Before = before;
        After = after;
        Field = field;
        Target = target;
        Previous = previous;
        Next = next;
    }

    public string Path { get; }

    /// <summary>The revision of <see cref="Before"/> (<see cref="ScannedNote.Revision"/>).</summary>
    public string Revision { get; }

    public string Before { get; }

    public string After { get; }

    /// <summary>The property as the schema spells it.</summary>
    public string Field { get; }

    /// <summary>The target column; null is "No value".</summary>
    public string? Target { get; }

    internal AppleValue? Previous { get; }

    internal AppleValue? Next { get; }

    /// <summary>
    /// The note content that restores the previous value, given the note's
    /// current content. Refused when the property changed since the move.
    /// A <c>zerus-id</c> the move added stays, as on the Mac.
    /// </summary>
    public string Undo(string current)
    {
        var fields = new AppleFrontmatter(current);
        var entry = fields.Entry(Field);
        if (entry is not null && entry.Value is null)
        {
            throw new NoteOperationException($"{Field} has a complex or duplicate value and was left unchanged.");
        }
        var value = entry?.Value;
        if (!(value is null ? Next is null : value.SameAs(Next)))
        {
            throw new NoteOperationException($"{Field} changed after the move. It was left unchanged.");
        }
        return fields.Setting(Field, Previous);
    }
}

/// <summary>
/// The Kanban board (<c>MacBoardInteraction.swift</c>, <c>MacBoardMoves.swift</c>):
/// its grouping field, columns, card moves (a front matter write planned as
/// the Mac's single-card bulk change) and column reordering (a layout
/// change to save with <see cref="CollectionViews.SaveView"/>).
/// <para>
/// Cards within a column follow the collection's sort; there is no stored
/// card order. The Mac also records each move in
/// <c>.zerus/native-bulk-history.json</c> for its Undo; that record is not
/// written here (see <see cref="BoardMove.Undo"/>).
/// </para>
/// </summary>
public static class CollectionBoard
{
    /// <summary><c>boardField</c>: the grouping property when it can be a
    /// board (not a relation or a multiple-value list).</summary>
    public static PropertyDefinition? Field(IReadOnlyList<PropertyDefinition> fields, CollectionLayout layout) =>
        fields.FirstOrDefault(field => !field.Hidden && field.Type is not (PropertyType.Unsupported or PropertyType.Relation)
            && !(field.Type == PropertyType.List && field.Multiple) && AppleText.EqualsIgnoringCase(field.Name, layout.GroupBy ?? string.Empty));

    /// <summary>The board's columns in display order.</summary>
    public static List<CollectionGroup> Columns(IReadOnlyList<ScannedNote> collection, PropertyDefinition field, CollectionLayout layout, IReadOnlyDictionary<string, List<string>>? pending = null) =>
        CollectionValues.BoardGroups(collection, field, layout.BoardColumnOrder.GetValueOrDefault(CollectionText.Lower(field.Name)) ?? [], pending);

    /// <summary><c>acceptsBoardDrop</c> for one card.</summary>
    public static bool Accepts(IReadOnlyList<ScannedNote> collection, IReadOnlyList<CollectionGroup> columns, PropertyDefinition field, string path, string? target) =>
        columns.Any(column => column.Value == target)
        && collection.FirstOrDefault(note => note.Path == path) is { } note
        && !CollectionValues.BoardValues(note, field.Name).SequenceEqual(target is null ? [] : [target], StringComparer.Ordinal);

    /// <summary>
    /// Plans moving the card at <paramref name="path"/> to <paramref name="target"/>
    /// (null clears the property), like <c>moveBoardCard</c>: the value is
    /// validated against the note's schema definition, a <c>zerus-id</c> is
    /// added when the note has none, and the property line is replaced in
    /// place (keeping its key spelling and comment). Moves the Mac sends to
    /// its review sheet (undefined property, invalid choice, unchanged value)
    /// are refused. <paramref name="vaultNotes"/> checks identifier uniqueness.
    /// </summary>
    public static BoardMove PrepareMove(
        IReadOnlyList<ScannedNote> collection,
        IReadOnlyList<ScannedNote> vaultNotes,
        CollectionSchema schema,
        PropertyDefinition field,
        IReadOnlyList<CollectionGroup> columns,
        string path,
        string? target) =>
        PrepareMove(collection, vaultNotes, schema, field, columns, path, target, () => Guid.NewGuid().ToString("D"));

    internal static BoardMove PrepareMove(
        IReadOnlyList<ScannedNote> collection,
        IReadOnlyList<ScannedNote> vaultNotes,
        CollectionSchema schema,
        PropertyDefinition field,
        IReadOnlyList<CollectionGroup> columns,
        string path,
        string? target,
        Func<string> newId)
    {
        if (!Accepts(collection, columns, field, path, target))
        {
            throw new NoteOperationException("The board changed. Drag the notes again.");
        }
        var scanned = collection.First(note => note.Path == path);
        AppleValue? value = target is null ? null : field.Type switch
        {
            PropertyType.Checkbox => new AppleValue(AppleValueKind.Checkbox, target == "true" ? "true" : "false", []),
            PropertyType.Number => new AppleValue(AppleValueKind.Number, target, []),
            _ => AppleValue.FromText(target),
        };
        var key = CollectionText.Lower(field.Name);
        if (field.Name.StartsWith("zerus-", StringComparison.OrdinalIgnoreCase)
            || schema.CheckedEffective(path).FirstOrDefault(definition => CollectionText.Lower(definition.Name) == key) is not { } definition)
        {
            throw new NoteOperationException($"{field.Name} is not defined for this note.");
        }
        Validate(definition, value);
        var original = new AppleNote(scanned.Path, scanned.Content);
        var entry = original.Frontmatter.Entry(definition.Name);
        if (entry is not null && entry.Value is null)
        {
            throw new NoteOperationException($"{definition.Name} has a complex or duplicate value and was left unchanged.");
        }
        var before = entry?.Value;
        if (before is null ? value is null : before.SameAs(value))
        {
            throw new NoteOperationException("Already has the requested values.");
        }
        var notes = vaultNotes.Select(note => new AppleNote(note.Path, note.Content)).ToList();
        var (identified, _) = NoteMoves.StableReference(original, notes, () => newId().ToLowerInvariant());
        var after = identified.Frontmatter.Setting(definition.Name, value);
        return new BoardMove(path, scanned.Revision, scanned.Content, after, definition.Name, target, before, value);
    }

    /// <summary><c>NativePropertyDefinition.validateValue</c> after the bulk
    /// planner's hidden/unsupported check.</summary>
    internal static void Validate(PropertyDefinition definition, AppleValue? value)
    {
        if (definition.Hidden || definition.Type == PropertyType.Unsupported)
        {
            throw new NoteOperationException("This property is hidden or unsupported.");
        }
        if (value is null)
        {
            return;
        }
        switch (definition.Type, value.Kind)
        {
            case (PropertyType.Checkbox, AppleValueKind.Checkbox):
            case (PropertyType.Text, AppleValueKind.Text):
            case (PropertyType.Relation, AppleValueKind.Text or AppleValueKind.List):
                return;
            case (PropertyType.Number, AppleValueKind.Number):
                if (CollectionText.SwiftDouble(value.Text) is not { } number || !double.IsFinite(number))
                    throw new NoteOperationException("Enter a finite number.");
                return;
            case (PropertyType.Date, AppleValueKind.Text):
                if (!PropertyFilter.IsDate(value.Text) || !DateOnly.TryParseExact(value.Text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                    throw new NoteOperationException("Choose a valid date.");
                return;
            case (PropertyType.Url, AppleValueKind.Text):
                if (value.Text.Length > 0 && !(Uri.TryCreate(value.Text, UriKind.Absolute, out var uri) && uri.Scheme.Length > 0))
                    throw new NoteOperationException("Enter a complete URL including its scheme.");
                return;
            case (PropertyType.List, AppleValueKind.Text or AppleValueKind.List):
                var selections = value.Kind == AppleValueKind.List ? value.Items : value.Text.Length == 0 ? [] : [value.Text];
                if (!definition.Multiple && selections.Count > 1)
                    throw new NoteOperationException("This list accepts one value.");
                if (!selections.All(item => definition.Options.Any(option => AppleText.EqualsIgnoringCase(option, item))))
                    throw new NoteOperationException("A selected list choice is not available on this note.");
                return;
            default:
                throw new NoteOperationException("The value does not match this property’s type.");
        }
    }

    /// <summary><c>reorderBoardDrop</c>: moves column <paramref name="source"/>
    /// to the position of <paramref name="target"/> and stores the whole
    /// order. Save the returned layout with <see cref="CollectionViews.SaveView"/>.</summary>
    public static CollectionLayout ReorderColumns(CollectionLayout layout, PropertyDefinition field, IReadOnlyList<CollectionGroup> columns, string? source, string? target)
    {
        var values = columns.Select(column => column.Value).ToList();
        var from = values.IndexOf(source);
        var to = values.IndexOf(target);
        if (source == target || from < 0 || to < 0)
        {
            throw new NoteOperationException("The board changed. Drag the column again.");
        }
        var moved = values[from];
        values.RemoveAt(from);
        values.Insert(to, moved);
        var next = layout.Clone();
        next.BoardColumnOrder[CollectionText.Lower(field.Name)] = values.Select(value => value ?? CollectionLayout.NoValue).ToList();
        return next;
    }
}

/// <summary>
/// <c>MacNoteCollection.filter</c> (native-macos/Sources/MacNavigation.swift):
/// the notes of a folder or smart collection, then
/// <see cref="CollectionFilters.Apply"/>. Archive and Trash always include
/// archived notes; Trash filters by the notes' original paths.
/// </summary>
public static class CollectionMembership
{
    public const string AllNotes = "All Notes";
    public const string Pinned = "Pinned";
    public const string Archive = "Archive";
    public const string Trash = "Trash";
    public const string Links = "Links";
    public const string Files = "Files";

    /// <param name="destination">A folder path, or a smart collection name.</param>
    /// <param name="folderCollection">Whether <paramref name="destination"/> is a folder.</param>
    /// <param name="hideSubtypes">Leave out notes in subfolders.</param>
    public static List<ScannedNote> Select(
        IReadOnlyList<ScannedNote> notes,
        string destination,
        bool folderCollection,
        CollectionFilters filters,
        string query = "",
        bool hideSubtypes = false,
        Func<ScannedNote, long?>? created = null,
        DateTimeOffset? now = null,
        TimeZoneInfo? zone = null)
    {
        bool InFolder(ScannedNote note) =>
            !CollectionText.Trashed(note.Path)
            && (hideSubtypes ? AppleText.Folder(note.Path) == destination : note.Path.StartsWith(destination + "/", StringComparison.Ordinal));
        var selected = notes.Where(note =>
        {
            if (folderCollection) return InFolder(note);
            var trashed = CollectionText.Trashed(note.Path);
            return destination switch
            {
                Trash => trashed,
                Archive => !trashed && note.Archived,
                Pinned => !trashed && note.Pinned,
                Links => !trashed && note.Path.StartsWith(".zerus/links/", StringComparison.Ordinal),
                Files => !trashed && (note.Path.StartsWith(".zerus/files/", StringComparison.Ordinal) || FileHub.Name(note.Content) is not null),
                AllNotes => !trashed && !note.Path.StartsWith(".zerus/", StringComparison.Ordinal),
                _ => InFolder(note),
            };
        }).ToList();
        var active = filters;
        if (!folderCollection && destination is Archive or Trash)
        {
            active = filters.Clone();
            active.IncludeArchived = true;
        }
        if (destination != Trash || folderCollection)
        {
            return active.Apply(selected, query, archiveOnly: destination == Archive && !folderCollection, created: created, now: now, zone: zone);
        }
        var byPath = selected.ToDictionary(note => note.Path[7..], StringComparer.Ordinal);
        var logical = selected.Select(note => note with { Path = note.Path[7..] }).ToList();
        return active.Apply(logical, query, created: created is null ? null : note => created(byPath[note.Path]), now: now, zone: zone)
            .Select(note => byPath[note.Path]).ToList();
    }
}
