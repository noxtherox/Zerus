using System.Text;
using Zerus.Core.Collections;

namespace Zerus.Core.Tests;

/// <summary>Collection views and filters: ports
/// native-ios/Tests/NativeCollectionFiltersTests.swift, the collection cases
/// of native-macos/Tests/MacCollectionTests.swift and the board case of
/// MacWorkspaceTests, plus exact <c>.zerus/views.json</c> and
/// <c>saved-views.json</c> bytes in the format Mac-written files use.</summary>
public sealed class CollectionTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-collections-{Guid.CreateVersion7()}");

    public CollectionTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string Full(string relative) => Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));

    private void Write(string relative, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Full(relative))!);
        File.WriteAllBytes(Full(relative), Encoding.UTF8.GetBytes(text));
    }

    private string Read(string relative) => Encoding.UTF8.GetString(File.ReadAllBytes(Full(relative)));

    private static long Day(string day) => DateTimeOffset.Parse(day + "T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture).ToUnixTimeMilliseconds();

    private static ScannedNote Note(string path, string content, long modifiedMs = 0)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var metadata = Metadata.ReadNoteMetadataOrDefault(content);
        return new ScannedNote(
            metadata.Id, path, path, Frontmatter.NoteTitle(content, name), content,
            metadata.Pinned, metadata.Archived, Metadata.ContentRevision(content),
            modifiedMs, Frontmatter.NoteProperties(content));
    }

    // ---- NativeCollectionFiltersTests ----

    [Fact]
    public void FavouriteSortDefaultsToNewestAndDrivesNewAndResetFilters()
    {
        Assert.Equal(NoteSort.CreatedDescending, CollectionFilters.Preferred(null));
        Assert.Equal(0, new CollectionFilters().ActiveCount(CollectionFilters.Preferred(null)));
        var preferred = CollectionFilters.Preferred("Title: A–Z");
        var filters = new CollectionFilters(preferred);
        Assert.Equal(NoteSort.TitleAscending, filters.Sort);
        Assert.Equal(0, filters.ActiveCount(preferred));
        filters.Sort = NoteSort.CreatedDescending;
        Assert.Equal(1, filters.ActiveCount(preferred));
        Assert.Equal(NoteSort.CreatedDescending, CollectionFilters.Preferred("Unknown"));
        // A stored view without a sort follows the favourite.
        Assert.Equal(NoteSort.TitleAscending, SharedFilters.Decode(new Dictionary<string, object?>(), preferred).Sort);
    }

    [Fact]
    public void ScannedCollectionsRetainTypedPropertyDatesFoldersBirthDatesAndFileFilters()
    {
        var fixtures = new (string Path, string Text)[]
        {
            ("Work/Alpha.md", "---\nScore: 1\nReady: true\nLabels: [Red, Blue]\nDue: 2026-11-01\n---\n# Alpha 2\nCafé evidence."),
            ("Work/Sub/Beta.md", "---\nScore: \"1\"\nReady: \"true\"\nLabels: [Blue]\nDue: 2026-11-08\nzerus-archived: true\n---\n# Alpha 10\nArchived evidence."),
            ("Work/Gamma.md", "---\nScore: 2\nReady: false\nLabels: [Green]\nDue: 2026-11-05\n---\n# Gamma\nOther evidence."),
            ("Pinned.md", "---\nzerus-pinned: true\n---\n# Pinned\nAlways first."),
            (".trash/Old.md", "# Old\nNever in ordinary collections."),
        };
        var notes = fixtures.Select(item => Note(item.Path, item.Text,
            Day(item.Path.Contains("Gamma", StringComparison.Ordinal) || item.Path.Contains("Old", StringComparison.Ordinal) || item.Path.Contains("Pinned", StringComparison.Ordinal) ? "2026-10-31" : "2026-11-01"))).ToList();
        long? Created(ScannedNote note) => Day(note.Path.Contains("Alpha", StringComparison.Ordinal) || note.Path.Contains("Old", StringComparison.Ordinal) ? "2026-10-01" : "2026-10-15");
        var now = DateTimeOffset.Parse("2026-11-07T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture);
        List<string> Paths(CollectionFilters filters, string query = "") =>
            filters.Apply(notes, query, created: Created, now: now, zone: TimeZoneInfo.Utc).Select(note => note.Path).ToList();

        var filters = new CollectionFilters();
        Assert.Equal("Pinned.md", Paths(filters)[0]);
        Assert.DoesNotContain("Work/Sub/Beta.md", Paths(filters));
        Assert.DoesNotContain(".trash/Old.md", Paths(filters));
        Assert.Equal(["Work/Alpha.md"], Paths(filters, "cafe"));
        filters.IncludeArchived = true;
        filters.Folders = ["Work"];
        Assert.Equal(["Work/Alpha.md", "Work/Gamma.md"], Paths(filters).Order(StringComparer.Ordinal));
        filters.Folders = [];
        filters.Date = NoteDateRange.Week;
        Assert.Equal(["Work/Alpha.md", "Work/Sub/Beta.md"], Paths(filters).Order(StringComparer.Ordinal));
        filters.Date = NoteDateRange.Today;
        Assert.Empty(Paths(filters));
        filters.Date = NoteDateRange.Any;
        var number = new CollectionValue(CollectionValueKind.Number, "1");
        var text = new CollectionValue(CollectionValueKind.Text, "1");
        filters.Properties = [new PropertyFilter("score") { Values = [number] }];
        Assert.Equal(["Work/Alpha.md"], Paths(filters));
        filters.Properties = [new PropertyFilter("Score") { Values = [text] }];
        Assert.Equal(["Work/Sub/Beta.md"], Paths(filters));
        filters.Properties.Add(new PropertyFilter("Ready") { Values = [new CollectionValue(CollectionValueKind.Checkbox, "false")] });
        Assert.Empty(Paths(filters));
        filters.MatchAnyProperty = true;
        Assert.Equal(["Work/Gamma.md", "Work/Sub/Beta.md"], Paths(filters).Order(StringComparer.Ordinal));
        filters.MatchAnyProperty = false;
        filters.Properties = [new PropertyFilter("Labels") { Values = [new(CollectionValueKind.Text, "Blue"), new(CollectionValueKind.Text, "Green")] }];
        Assert.Equal(3, Paths(filters).Count);
        filters.Properties = [new PropertyFilter("Ready")];
        Assert.Equal(3, Paths(filters).Count);
        filters.Properties = [new PropertyFilter("Ready") { Values = [] }];
        Assert.Empty(Paths(filters));
        var comparisons = new (PropertyDateComparison, string, string, string[])[]
        {
            (PropertyDateComparison.On, "2026-11-05", "", ["Work/Gamma.md"]),
            (PropertyDateComparison.Before, "2026-11-05", "", ["Work/Alpha.md"]),
            (PropertyDateComparison.After, "2026-11-05", "", ["Work/Sub/Beta.md"]),
            (PropertyDateComparison.OnOrBefore, "2026-11-05", "", ["Work/Alpha.md", "Work/Gamma.md"]),
            (PropertyDateComparison.OnOrAfter, "2026-11-05", "", ["Work/Gamma.md", "Work/Sub/Beta.md"]),
            (PropertyDateComparison.Between, "2026-11-08", "2026-11-05", ["Work/Gamma.md", "Work/Sub/Beta.md"]),
        };
        foreach (var (comparison, date, end, expected) in comparisons)
        {
            filters.Properties = [new PropertyFilter("Due") { DateComparison = comparison, Date = date, EndDate = end }];
            Assert.Equal(expected, Paths(filters).Order(StringComparer.Ordinal));
        }
        var options = CollectionFilters.Options(notes);
        Assert.True(options.Single(option => option.Name == "Due").IsDate);
        Assert.DoesNotContain(options, option => option.Name.StartsWith("zerus-", StringComparison.Ordinal));
        Assert.Equal(3, options.Single(option => option.Name == "Score").Values.Count);
        Assert.Equal(["Due", "Labels", "Ready", "Score"], options.Select(option => option.Name));

        filters = new CollectionFilters { IncludeArchived = true };
        var unpinned = notes.Where(note => !note.Pinned && !note.Path.StartsWith(".trash/", StringComparison.Ordinal)).ToList();
        var expectedOrders = new (NoteSort, string[])[]
        {
            (NoteSort.TitleAscending, ["Work/Alpha.md", "Work/Sub/Beta.md", "Work/Gamma.md"]),
            (NoteSort.TitleDescending, ["Work/Gamma.md", "Work/Sub/Beta.md", "Work/Alpha.md"]),
            (NoteSort.CreatedAscending, ["Work/Alpha.md", "Work/Gamma.md", "Work/Sub/Beta.md"]),
            (NoteSort.CreatedDescending, ["Work/Gamma.md", "Work/Sub/Beta.md", "Work/Alpha.md"]),
            (NoteSort.UpdatedAscending, ["Work/Gamma.md", "Work/Alpha.md", "Work/Sub/Beta.md"]),
            (NoteSort.UpdatedDescending, ["Work/Alpha.md", "Work/Sub/Beta.md", "Work/Gamma.md"]),
        };
        foreach (var (sort, order) in expectedOrders)
        {
            filters.Sort = sort;
            Assert.Equal(order, filters.Apply(unpinned, created: Created).Select(note => note.Path));
        }

        var files = new[] { "Reports/Old.pdf", "Reports/New.txt" };
        var dates = new Dictionary<string, FileDates>
        {
            ["Reports/Old.pdf"] = new(Day("2026-10-31"), Day("2026-10-01")),
            ["Reports/New.txt"] = new(Day("2026-11-01"), Day("2026-10-15")),
        };
        filters = new CollectionFilters { Extensions = ["pdf"] };
        Assert.Equal(["Reports/Old.pdf"], filters.ApplyFiles(files, dates));
        filters.Extensions = [];
        filters.Sort = NoteSort.CreatedDescending;
        Assert.Equal(["Reports/New.txt", "Reports/Old.pdf"], filters.ApplyFiles(files, dates));
        filters.Date = NoteDateRange.Week;
        Assert.Equal(["Reports/New.txt"], filters.ApplyFiles(files, dates, now: now, zone: TimeZoneInfo.Utc));
        filters.Date = NoteDateRange.Any;
        filters.Properties = [new PropertyFilter("Ready")];
        Assert.Empty(filters.ApplyFiles(files, dates));

        var declaredText = CollectionSchema.FromBytes(Encoding.UTF8.GetBytes("{\"Work\":[{\"name\":\"Due\",\"type\":\"text\"}]}"));
        Assert.False(CollectionFilters.Options(notes, declaredText.Effective).Single(option => option.Name == "Due").IsDate);

        var hubs = new[]
        {
            Note(".zerus/files/Manual.md", "---\nzerus-file-id: manual\nzerus-file-name: Manual.PDF\nzerus-file-kind: vault\nzerus-file-path: Reports/Old.pdf\n---\n# Zed\nPortable document note."),
            Note(".zerus/files/Text.md", "---\nzerus-file-id: text\nzerus-file-name: Zeta.txt\nzerus-file-kind: vault\nzerus-file-path: Reports/New.txt\n---\n# Aardvark\nAnother document note."),
        };
        filters = new CollectionFilters { Extensions = ["pdf"] };
        Assert.Equal([".zerus/files/Manual.md"], filters.Apply(hubs).Select(note => note.Path));
        filters.Extensions = [];
        filters.Sort = NoteSort.TitleAscending;
        Assert.Equal(["Zed", "Aardvark"], filters.Apply(hubs, fileNames: true).Select(note => note.Title));
    }

    [Fact]
    public void ConditionsMatchEmptyCheckboxNumberAndRelativeDatesAgainstTheLocalDay()
    {
        var now = DateTimeOffset.Parse("2026-11-27T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture); // Friday
        bool Match(PropertyFilter filter, string text) => filter.Matches("---\n" + text + "\n---\nBody", now, TimeZoneInfo.Utc);
        var empty = new PropertyFilter("ADO ID") { Condition = PropertyCondition.Empty };
        Assert.True(Match(empty, "Title: A"));
        Assert.True(Match(empty, "ADO ID:"));
        Assert.True(Match(empty, "ado id: []"));
        Assert.False(Match(empty, "ADO ID: 123"));
        var filled = new PropertyFilter("ADO ID") { Condition = PropertyCondition.NotEmpty };
        Assert.True(Match(filled, "ADO ID: 123"));
        Assert.False(Match(filled, "ADO ID:"));
        Assert.False(Match(filled, "Title: A"));
        var isChecked = new PropertyFilter("Done") { Condition = PropertyCondition.Checked };
        var isUnchecked = new PropertyFilter("Done") { Condition = PropertyCondition.Unchecked };
        Assert.True(Match(isChecked, "Done: true"));
        Assert.False(Match(isChecked, "Done: false"));
        Assert.False(Match(isChecked, "Done: \"true\""));
        Assert.True(Match(isUnchecked, "Done: false"));
        Assert.True(Match(isUnchecked, "Title: A"));
        Assert.False(Match(isUnchecked, "Done: true"));
        var number = new PropertyFilter("Points") { Condition = PropertyCondition.Number, NumberComparison = NumberComparison.Greater, Number = "3" };
        Assert.True(Match(number, "Points: 5"));
        Assert.False(Match(number, "Points: 3"));
        Assert.False(Match(number, "Points: \"5\""));
        Assert.False(Match(number, "Title: A"));
        number.NumberComparison = NumberComparison.Between;
        number.EndNumber = "1.5";
        Assert.True(Match(number, "Points: 2"));
        Assert.False(Match(number, "Points: 5"));
        number.Number = "abc";
        Assert.False(number.IsComplete);
        Assert.True(Match(number, "Points: 99"));
        var cases = new (RelativeDate, (string, bool)[])[]
        {
            (RelativeDate.Overdue, [("2026-11-26", true), ("2026-11-27", false)]),
            (RelativeDate.Today, [("2026-11-27", true), ("2026-11-28", false)]),
            (RelativeDate.Next7, [("2026-11-27", true), ("2026-12-03", true), ("2026-12-04", false), ("2026-11-26", false)]),
            (RelativeDate.ThisWeek, [("2026-11-23", true), ("2026-11-29", true), ("2026-11-22", false), ("2026-11-30", false)]),
            (RelativeDate.ThisMonth, [("2026-11-01", true), ("2026-11-30", true), ("2026-12-01", false)]),
            (RelativeDate.Upcoming, [("2026-11-28", true), ("2026-11-27", false)]),
        };
        foreach (var (range, expectations) in cases)
        {
            var filter = new PropertyFilter("Due") { Condition = PropertyCondition.RelativeDate, RelativeDate = range };
            foreach (var (date, expected) in expectations)
            {
                Assert.True(expected == Match(filter, "Due: " + date), $"{range} {date}");
            }
        }
    }

    // ---- MacCollectionTests ----

    [Fact]
    public void SavedViewConditionsRoundTripAndLeaveOlderClientsAPresenceFilter()
    {
        var filters = new CollectionFilters
        {
            Properties =
            [
                new PropertyFilter("ADO ID") { Condition = PropertyCondition.Empty },
                new PropertyFilter("Done") { Condition = PropertyCondition.Unchecked },
                new PropertyFilter("Points") { Condition = PropertyCondition.Number, NumberComparison = NumberComparison.Between, Number = "2", EndNumber = "8" },
                new PropertyFilter("Due") { Condition = PropertyCondition.RelativeDate, RelativeDate = RelativeDate.Overdue },
            ],
        };
        Assert.True(SharedFilters.CanPersist(filters));
        var into = AppleJson.Parse(Encoding.UTF8.GetBytes("{\"properties\":[{\"name\":\"Due\",\"date\":{\"operator\":\"on\",\"date\":\"2026-11-01\"},\"futureKey\":1}]}"));
        var raw = SharedFilters.Patch(filters, into);
        Assert.Equal(
            "{\"date\":null,\"properties\":[{\"condition\":{\"kind\":\"empty\"},\"name\":\"ADO ID\",\"valueKeys\":null},{\"condition\":{\"kind\":\"unchecked\"},\"name\":\"Done\",\"valueKeys\":null},"
            + "{\"condition\":{\"endValue\":8,\"kind\":\"number\",\"operator\":\"between\",\"value\":2},\"name\":\"Points\",\"valueKeys\":null},"
            + "{\"condition\":{\"kind\":\"relative-date\",\"range\":\"before-today\"},\"futureKey\":1,\"name\":\"Due\",\"valueKeys\":null}],\"propertyMatch\":\"all\",\"showArchived\":false,\"sort\":\"created-desc\"}",
            AppleJson.Write(raw, false));
        var decoded = SharedFilters.Decode(AppleJson.Parse(Encoding.UTF8.GetBytes(AppleJson.Write(raw, false))), NoteSort.CreatedDescending).Properties;
        Assert.Equal([PropertyCondition.Empty, PropertyCondition.Unchecked, PropertyCondition.Number, PropertyCondition.RelativeDate], decoded.Select(filter => filter.Condition!.Value));
        Assert.Equal(NumberComparison.Between, decoded[2].NumberComparison);
        Assert.Equal("2", decoded[2].Number);
        Assert.Equal("8", decoded[2].EndNumber);
        Assert.Equal(RelativeDate.Overdue, decoded[3].RelativeDate);
        filters.Properties = [new PropertyFilter("Points") { Condition = PropertyCondition.Number, Number = "" }];
        Assert.False(SharedFilters.CanPersist(filters));
    }

    [Fact]
    public void SharedFiltersDecodeValueKeysDatesAndTheDesktopNormalization()
    {
        var raw = AppleJson.Parse(Encoding.UTF8.GetBytes(
            "{\"sort\":\"title-desc\",\"date\":\"last-7-days\",\"showArchived\":true,\"propertyMatch\":\"any\",\"properties\":["
            + "{\"name\":\" Status \",\"valueKeys\":[\"string:Done\",\"number:2\",\"boolean:true\",\"bogus\"]},"
            + "{\"name\":\"Kind\",\"valueKey\":\"string:Idea\"},"
            + "{\"name\":\"Empty\",\"valueKeys\":[]},"
            + "{\"name\":\"Due\",\"valueKeys\":[],\"date\":{\"operator\":\"between\",\"date\":\"2026-01-01\",\"endDate\":\"2026-01-31\"}},"
            + "{\"name\":\"Bad\",\"condition\":{\"kind\":\"number\",\"operator\":\"gt\",\"value\":true}},"
            + "{\"name\":\"\"}]}"));
        var filters = SharedFilters.Decode(raw, NoteSort.CreatedDescending);
        Assert.Equal(NoteSort.TitleDescending, filters.Sort);
        Assert.Equal(NoteDateRange.Week, filters.Date);
        Assert.True(filters.IncludeArchived);
        Assert.True(filters.MatchAnyProperty);
        Assert.Equal(["Status", "Kind", "Due", "Bad"], filters.Properties.Select(filter => filter.Name));
        Assert.Equal(3, filters.Properties[0].Values!.Count);
        Assert.Contains(new CollectionValue(CollectionValueKind.Checkbox, "true"), filters.Properties[0].Values!);
        Assert.Equal([new CollectionValue(CollectionValueKind.Text, "Idea")], filters.Properties[1].Values!);
        Assert.Equal(PropertyDateComparison.Between, filters.Properties[2].DateComparison);
        Assert.Empty(filters.Properties[2].Values!);
        Assert.Null(filters.Properties[3].Condition);
        Assert.Null(filters.Properties[3].Values);
        // Value keys are written sorted by kind and value; valueKey is replaced.
        var patched = SharedFilters.Patch(filters, raw);
        Assert.Equal(
            "[{\"name\":\"Status\",\"valueKeys\":[\"boolean:true\",\"number:2\",\"string:Done\"]},{\"name\":\"Kind\",\"valueKeys\":[\"string:Idea\"]},"
            + "{\"date\":{\"date\":\"2026-01-01\",\"endDate\":\"2026-01-31\",\"operator\":\"between\"},\"name\":\"Due\",\"valueKeys\":[]},{\"name\":\"Bad\",\"valueKeys\":null}]",
            AppleJson.Write(patched["properties"], false));
    }

    [Fact]
    public void GalleryRelationsProduceDistinctObservedGroupsInCollectionOrder()
    {
        static ScannedNote Item(string id, string? value) =>
            Note(id + ".md", "---\nzerus-id: " + id + "\n" + (value is null ? "" : "Related: " + value + "\n") + "---\n# " + id + "\n");
        var notes = new[] { Item("empty", "[]"), Item("multiple", "[beta, alpha, beta]"), Item("single", "alpha"), Item("literal", "'No value'"), Item("absent", null) };
        var groups = CollectionValues.GalleryGroups(notes, "Related");
        Assert.Equal([null, "beta", "alpha", "No value"], groups.Select(group => group.Value));
        Assert.Equal([["empty.md", "absent.md"], ["multiple.md"], ["multiple.md", "single.md"], ["literal.md"]], groups.Select(group => group.Notes.Select(note => note.Path).ToArray()));
        Assert.Equal(4, groups.Select(group => group.Id).Distinct().Count());
        Assert.Empty(CollectionValues.GalleryGroups([], "Related"));
        var typed = CollectionValues.GalleryGroups([Item("checked", "true"), Item("text", "'true'"), Item("unchecked", "false")], "Related");
        Assert.Equal([true, null, false], typed.Select(group => group.Checkbox));
        Assert.Equal(3, typed.Select(group => group.Id).Distinct().Count());
        var target = Note("Folder/A.md", "---\nzerus-id: beta\n---\n# Note A\n");
        var aliases = Item("aliases", "[zerus:beta, 'Note A', 'note a', 'Folder/A', 'zerus:beta|Alias', missing-one, missing-two]");
        var resolved = CollectionValues.GalleryGroups([aliases], "Related", [target, aliases]);
        Assert.Equal(3, resolved.Count);
        Assert.Equal("Folder/A.md", resolved[0].RelationPath);
        Assert.Equal(["aliases.md"], resolved[0].Notes.Select(note => note.Path));
        Assert.Equal(["missing-one", "missing-two"], resolved.Skip(1).Select(group => group.Value));
    }

    [Fact]
    public void CalendarBucketsLocalDaysAndOrdersTheMonthThenUndatedNotes()
    {
        var notes = new[]
        {
            Note("Work/B.md", "---\nDue: 2026-11-14\n---\n# B\n"),
            Note("Work/A.md", "---\nDue: 2026-11-03T09:00\n---\n# A\n"),
            Note("Work/C.md", "---\nOwner: Grace\n---\n# C\n"),
            Note("Work/D.md", "---\nDue: 2026-12-01\n---\n# D\n"),
            Note("Work/E.md", "---\nDue: 2026-02-30\n---\n# E\n"),
            Note("Work/F.md", "---\nDue: 2026-11-14\n---\n# F\n"),
        };
        var buckets = CollectionValues.Calendar(notes, "Due", 2026, 11);
        Assert.Equal(["Work/B.md", "Work/F.md"], buckets.Dated["2026-11-14"].Select(note => note.Path));
        Assert.Equal(["Work/C.md", "Work/E.md"], buckets.Dated[""].Select(note => note.Path));
        Assert.Equal(["Work/A.md", "Work/B.md", "Work/F.md", "Work/C.md", "Work/E.md"], buckets.Order);
    }

    [Fact]
    public void FieldsTableCellsAndCoversFollowTheMacViews()
    {
        var schema = CollectionSchema.FromBytes(Encoding.UTF8.GetBytes(
            "{\"Work\":[{\"name\":\"Status\",\"type\":\"list\",\"listOptions\":[\"Draft\",\"Done\"]},{\"name\":\"Secret\",\"type\":\"text\",\"relationHidden\":true},{\"name\":\"Due\",\"type\":\"date\"},{\"name\":\"Owner\",\"type\":\"relation\"}]}"));
        var person = Note("People/Ada.md", "---\nzerus-id: ada\n---\n# Ada Lovelace\n");
        var note = Note("Work/A.md", "---\nStatus: Draft\nSecret: x\nDue: 2026-11-03\nOwner: \"zerus:ada\"\nTags: [a, b, c, d, e, f, g]\nDone: true\n---\n# A\n\n```md\n![Not a cover](missing.png)\n```\n\n![First illustration|320](z-first.png)\n\n![Later](later.png)\n");
        var fields = CollectionValues.Fields([note], schema, "Work");
        Assert.Equal(["Done", "Due", "Owner", "Status", "Tags"], fields.Select(field => field.Name));
        Assert.Equal(PropertyType.Checkbox, fields[0].Type);
        Assert.Equal(PropertyType.List, fields[4].Type);
        var layout = new CollectionLayout { VisibleProperties = ["tags", "Missing", "due"], GroupBy = "status", DateProperty = "DUE" };
        Assert.Equal(["Tags", "Due"], CollectionValues.VisibleFields(fields, layout).Select(field => field.Name));
        Assert.Equal("Status", CollectionValues.GroupingField(fields, layout, ViewMode.Table)!.Name);
        Assert.Equal("Due", CollectionValues.CalendarField(fields, layout)!.Name);
        var tags = CollectionValues.Cell(note, fields[4]);
        Assert.Equal(TableCellKind.Chips, tags.Kind);
        Assert.Equal(["a", "b", "c", "d", "e", "f"], tags.Chips);
        Assert.Equal(1, tags.More);
        Assert.Equal("03/11/2026", CollectionValues.Cell(note, fields[1], "DD/MM/YYYY").Text);
        Assert.Equal(["Ada Lovelace"], CollectionValues.Cell(note, fields[2], notes: [person, note]).Chips);
        Assert.True(CollectionValues.Cell(note, fields[0]).Checked);
        Assert.Equal(TableCellKind.Empty, CollectionValues.Cell(person, fields[3]).Kind);
        var cover = CollectionValues.Cover(note, _root)!;
        Assert.Equal("z-first.png", cover.Reference);
        Assert.Equal("First illustration", cover.Caption);
        Assert.Equal(Path.Combine(_root, "Work", "z-first.png"), cover.Candidates[0]);
        Assert.Null(CollectionValues.Cover(Note("Work/Code.md", "```md\n![Example](missing.png)\n```\n"), _root));
        Assert.Empty(CollectionValues.Cover(Note("Work/Remote.md", "![Remote](https://example.invalid/cover.png)\n"), _root)!.Candidates);
    }

    // ---- MacWorkspaceTests: board ----

    [Fact]
    public void BoardStoredArraysKeepDistinctColumnsAndMovesRemainUndoable()
    {
        var schema = CollectionSchema.FromBytes(Encoding.UTF8.GetBytes("{\"Work\":[{\"name\":\"Status\",\"type\":\"list\",\"listOptions\":[\"Draft\",\"Review\",\"Done\",\"Draft, Review\"],\"listMultiple\":false}]}"));
        Write(".zerus/views.json", "{\"Work\":{\"mode\":\"board\",\"groupBy\":\"Status\",\"boardColumnOrder\":{\"status\":[\"Review\",\"Draft\",\"__no_value__\"]}}}");
        const string original = "---\nzerus-id: a\nStatus: [Draft, Review] # keep status\nforeign: {nested: true}\n---\n# A\n\nKeep this body.\n";
        var notes = new List<ScannedNote>
        {
            Note("Work/A.md", original),
            Note("Work/B.md", "---\nStatus: \"Draft, Review\"\n---\n# B\n"),
            Note("Work/C.md", "---\nStatus: []\n---\n# C\n"),
            Note("Work/D.md", "---\nStatus: [Draft, Draft]\n---\n# D\n"),
            Note("Work/E.md", "---\nStatus: Queued\n---\n# E\n"),
            Note("Work/F.md", "---\nStatus: Draft\n---\n# F\n"),
        };
        var views = CollectionViews.Load(_root);
        Assert.Equal(ViewMode.Kanban, views.Mode("Work"));
        var layout = views.Layout("Work")!;
        var field = CollectionBoard.Field(CollectionValues.Fields(notes, schema, "Work"), layout)!;
        Assert.False(field.Multiple);
        var columns = CollectionBoard.Columns(notes, field, layout);
        Assert.Equal(["Review", "Draft", null, "Done", "Draft, Review", "Queued"], columns.Select(column => column.Value));
        List<string> Members(string? column) => CollectionBoard.Columns(notes, field, layout).First(group => group.Value == column).Notes.Select(note => note.Path).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Work/A.md"], Members("Review"));
        Assert.Equal(["Work/A.md", "Work/D.md", "Work/F.md"], Members("Draft"));
        Assert.Equal(["Work/B.md"], Members("Draft, Review"));
        Assert.Equal(["Work/C.md"], Members(null));
        Assert.Equal(["Work/E.md"], Members("Queued"));
        Assert.Empty(Members("Done"));

        // A column that is not an option is refused like the Mac's review sheet.
        var invalid = Assert.Throws<NoteOperationException>(() => CollectionBoard.PrepareMove(notes, notes, schema, field, columns, "Work/F.md", "Queued"));
        Assert.Contains("choice", invalid.Message, StringComparison.Ordinal);
        Assert.Throws<NoteOperationException>(() => CollectionBoard.PrepareMove(notes, notes, schema, field, columns, "Work/F.md", "Draft"));

        var queued = CollectionBoard.PrepareMove(notes, notes, schema, field, columns, "Work/E.md", "Done", () => "NEW-ID");
        // The Mac's bulk planner gives the note a zerus-id first, then sets the value.
        Assert.Equal("---\nStatus: \"Done\"\nzerus-id: \"new-id\"\n---\n# E\n", queued.After);
        Assert.Equal("---\nStatus: \"Queued\"\nzerus-id: \"new-id\"\n---\n# E\n", queued.Undo(queued.After));

        Assert.True(CollectionBoard.Accepts(notes, columns, field, "Work/A.md", "Draft, Review"));
        var move = CollectionBoard.PrepareMove(notes, notes, schema, field, columns, "Work/A.md", "Draft, Review");
        Assert.Equal(original.Replace("Status: [Draft, Review] # keep status", "Status: \"Draft, Review\" # keep status", StringComparison.Ordinal), move.After);
        Assert.Equal(notes[0].Revision, move.Revision);
        notes[0] = Note("Work/A.md", move.After);
        Assert.Empty(Members("Review"));
        Assert.Equal(["Work/A.md", "Work/B.md"], Members("Draft, Review"));
        Assert.False(CollectionBoard.Accepts(notes, CollectionBoard.Columns(notes, field, layout), field, "Work/A.md", "Draft, Review"));
        Assert.Equal(original.Replace("Status: [Draft, Review] # keep status", "Status: [\"Draft\", \"Review\"] # keep status", StringComparison.Ordinal), move.Undo(move.After));
        Assert.Throws<NoteOperationException>(() => move.Undo(original));

        // Clearing to "No value" removes the line, keeping its comment.
        var cleared = CollectionBoard.PrepareMove(notes, notes, schema, field, CollectionBoard.Columns(notes, field, layout), "Work/A.md", null);
        Assert.Equal("---\nzerus-id: a\n# keep status\nforeign: {nested: true}\n---\n# A\n\nKeep this body.\n", cleared.After);

        // An undefined (inferred) property cannot be moved.
        var plain = CollectionSchema.FromBytes(null);
        var inferred = CollectionBoard.Field(CollectionValues.Fields(notes, plain, "Work"), layout)!;
        var refused = Assert.Throws<NoteOperationException>(() => CollectionBoard.PrepareMove(notes, notes, plain, inferred, CollectionBoard.Columns(notes, inferred, layout), "Work/E.md", "Draft"));
        Assert.Equal("Status is not defined for this note.", refused.Message);

        // Column reordering stores the whole order under the lowercased name.
        var reordered = CollectionBoard.ReorderColumns(layout, field, columns, "Queued", "Review");
        Assert.Equal(["Queued", "Review", "Draft", "__no_value__", "Done", "Draft, Review"], reordered.BoardColumnOrder["status"]);
        CollectionViews.SaveView(_root, "Work", ViewMode.Kanban, reordered);
        Assert.Equal(
            "{\n  \"Work\" : {\n    \"boardColumnOrder\" : {\n      \"status\" : [\n        \"Queued\",\n        \"Review\",\n        \"Draft\",\n        \"__no_value__\",\n        \"Done\",\n        \"Draft, Review\"\n      ]\n    },\n"
            + "    \"dateProperty\" : null,\n    \"groupBy\" : \"Status\",\n    \"mode\" : \"board\",\n    \"visibleProperties\" : [\n\n    ]\n  }\n}",
            Read(".zerus/views.json"));
    }

    // ---- views.json and saved-views.json bytes ----

    [Fact]
    public void ViewsJsonIsWrittenLikeTheMacAndKeepsOtherClientsKeys()
    {
        CollectionViews.SaveView(_root, "Work/Sub", ViewMode.Table, new CollectionLayout(AppleJson.Parse(Encoding.UTF8.GetBytes("{\"groupBy\":\" Status \",\"visibleProperties\":[\"Owner\",\"owner\",\" \"]}")) as Dictionary<string, object?> ?? []));
        Assert.Equal(
            "{\n  \"Work/Sub\" : {\n    \"boardColumnOrder\" : {\n\n    },\n    \"dateProperty\" : null,\n    \"groupBy\" : \"Status\",\n    \"mode\" : \"table\",\n    \"visibleProperties\" : [\n      \"Owner\"\n    ]\n  }\n}",
            Read(".zerus/views.json"));
        // Filters only (as the Mac's "Notes" entry shows): the layout is untouched.
        CollectionViews.SaveFilters(_root, "Notes", new CollectionFilters());
        var filtersOnly = "  \"Notes\" : {\n    \"filters\" : {\n      \"date\" : null,\n      \"properties\" : [\n\n      ],\n      \"propertyMatch\" : \"all\",\n      \"showArchived\" : false,\n      \"sort\" : \"created-desc\"\n    }\n  },\n";
        Assert.StartsWith("{\n" + filtersOnly + "  \"Work/Sub\" : {", Read(".zerus/views.json"), StringComparison.Ordinal);

        // Desktop keys survive both kinds of save.
        Write(".zerus/views.json", "{\"Docs\":{\"mode\":\"gallery\",\"cardSize\":\"large\",\"filters\":{\"typeKeys\":[],\"fileExtensions\":[\"pdf\"],\"sort\":\"title-asc\",\"properties\":[{\"name\":\"Kind\",\"valueKeys\":[\"string:Idea\"],\"futureKey\":true}]}}}");
        var views = CollectionViews.Load(_root);
        var filters = views.Filters("Docs", NoteSort.CreatedDescending)!;
        Assert.Equal(NoteSort.TitleAscending, filters.Sort);
        Assert.Equal(ViewMode.Gallery, views.Mode("Docs"));
        filters.Properties[0].Values!.Add(new CollectionValue(CollectionValueKind.Text, "Bug"));
        filters.Date = NoteDateRange.Month;
        CollectionViews.SaveFilters(_root, "Docs", filters);
        CollectionViews.SaveView(_root, "Docs", ViewMode.Calendar, new CollectionLayout { DateProperty = "Due" });
        Assert.Equal(
            "{\n  \"Docs\" : {\n    \"boardColumnOrder\" : {\n\n    },\n    \"cardSize\" : \"large\",\n    \"dateProperty\" : \"Due\",\n    \"filters\" : {\n      \"date\" : \"last-30-days\",\n      \"fileExtensions\" : [\n        \"pdf\"\n      ],\n"
            + "      \"properties\" : [\n        {\n          \"futureKey\" : true,\n          \"name\" : \"Kind\",\n          \"valueKeys\" : [\n            \"string:Bug\",\n            \"string:Idea\"\n          ]\n        }\n      ],\n"
            + "      \"propertyMatch\" : \"all\",\n      \"showArchived\" : false,\n      \"sort\" : \"title-asc\",\n      \"typeKeys\" : [\n\n      ]\n    },\n    \"groupBy\" : null,\n    \"mode\" : \"calendar\",\n    \"visibleProperties\" : [\n\n    ]\n  }\n}",
            Read(".zerus/views.json"));

        // Fractional numbers are Swift Doubles, printed with %.17g.
        var fraction = new CollectionFilters { Properties = [new PropertyFilter("Points") { Condition = PropertyCondition.Number, Number = "2.5" }] };
        CollectionViews.SaveFilters(_root, "Docs", fraction);
        Assert.Contains("\"value\" : 2.5\n", Read(".zerus/views.json"), StringComparison.Ordinal);
        fraction.Properties[0].Number = "0.1";
        CollectionViews.SaveFilters(_root, "Docs", fraction);
        Assert.Contains("\"value\" : 0.10000000000000001\n", Read(".zerus/views.json"), StringComparison.Ordinal);

        // Refusals: unfinished filters, unsupported shapes.
        var before = Read(".zerus/views.json");
        fraction.Properties[0].Number = "";
        Assert.Throws<NoteOperationException>(() => CollectionViews.SaveFilters(_root, "Docs", fraction));
        Assert.Equal(before, Read(".zerus/views.json"));
        Write(".zerus/views.json", "{\"Docs\":null}");
        Assert.Throws<NoteOperationException>(() => CollectionViews.SaveView(_root, "Docs", ViewMode.List, new CollectionLayout()));
        Assert.Null(CollectionViews.Load(_root).Mode("Docs"));
        Write(".zerus/views.json", "[]");
        Assert.Throws<NoteOperationException>(() => CollectionViews.Load(_root));
        Write(".zerus/views.json", "{\"Docs\":{\"boardColumnOrder\":{\"Status\":[\"A\"],\"status\":[\"B\"]}}}");
        var ambiguous = CollectionViews.Load(_root).Layout("Docs")!;
        Assert.True(ambiguous.AmbiguousColumnOrder);
        Assert.Throws<NoteOperationException>(() => CollectionViews.SaveView(_root, "Docs", ViewMode.Kanban, ambiguous));
    }

    [Fact]
    public void SavedViewsAreCreatedReplacedRenamedAppliedAndDeletedLikeTheMac()
    {
        Write(".zerus/views.json", "{\"Work\":{\"mode\":\"table\",\"cardSize\":\"small\",\"filters\":{\"typeKeys\":[],\"sort\":\"updated-desc\"}}}");
        var filters = new CollectionFilters(NoteSort.UpdatedDescending) { Properties = [new PropertyFilter("Epic")] };
        var ids = new Queue<string>(["867F0BF8-E3DD-4ECC-882A-8F56A8B89D6B", "4c55ac08-f388-4a31-b02e-27430e92b513"]);
        SavedViews.Save(_root, "Work", " Pending ", ViewMode.List, new CollectionLayout { GroupBy = "Epic" }, filters, ids.Dequeue);
        Assert.Equal(
            "{\n  \"Work\" : [\n    {\n      \"config\" : {\n        \"boardColumnOrder\" : {\n\n        },\n        \"cardSize\" : \"small\",\n        \"dateProperty\" : null,\n        \"filters\" : {\n          \"date\" : null,\n"
            + "          \"properties\" : [\n            {\n              \"name\" : \"Epic\",\n              \"valueKeys\" : null\n            }\n          ],\n          \"propertyMatch\" : \"all\",\n          \"showArchived\" : false,\n          \"sort\" : \"updated-desc\",\n          \"typeKeys\" : [\n\n          ]\n        },\n"
            + "        \"groupBy\" : \"Epic\",\n        \"mode\" : \"list\",\n        \"visibleProperties\" : [\n\n        ]\n      },\n      \"id\" : \"867f0bf8-e3dd-4ecc-882a-8f56a8b89d6b\",\n      \"name\" : \"Pending\"\n    }\n  ]\n}",
            Read(".zerus/saved-views.json"));
        // Same name in another case replaces it and keeps its id.
        SavedViews.Save(_root, "Work", "pending", ViewMode.Table, new CollectionLayout(), filters, ids.Dequeue);
        var entries = SavedViews.Load(_root).Entries("Work");
        Assert.Equal("867f0bf8-e3dd-4ecc-882a-8f56a8b89d6b", Assert.Single(entries).Id);
        Assert.Equal("pending", entries[0].Name);
        Assert.Equal(ViewMode.Table, entries[0].Mode);
        Assert.Equal(["Epic"], entries[0].Filters(NoteSort.CreatedDescending).Properties.Select(filter => filter.Name));
        SavedViews.Save(_root, "Work", "Table", ViewMode.Gallery, new CollectionLayout(), new CollectionFilters(), ids.Dequeue);
        entries = SavedViews.Load(_root).Entries("Work");
        Assert.Equal(["pending", "Table"], entries.Select(entry => entry.Name));
        Assert.Equal("A saved view already uses this name.", Assert.Throws<NoteOperationException>(() => SavedViews.Rename(_root, "Work", entries[0], "TABLE")).Message);
        SavedViews.Rename(_root, "Work", entries[0], "Pending");
        // The read entry is now stale.
        Assert.Throws<NoteOperationException>(() => SavedViews.Delete(_root, "Work", entries[0]));
        entries = SavedViews.Load(_root).Entries("Work");

        // Applying merges the saved config over the folder's current view.
        Write(".zerus/views.json", "{\"Work\":{\"mode\":\"board\",\"extra\":1}}");
        SavedViews.Apply(_root, "Work", entries[1]);
        var applied = CollectionViews.Load(_root);
        Assert.Equal(ViewMode.Gallery, applied.Mode("Work"));
        Assert.Contains("\"extra\" : 1,", Read(".zerus/views.json"), StringComparison.Ordinal);

        SavedViews.Delete(_root, "Work", entries[1]);
        SavedViews.Delete(_root, "Work", SavedViews.Load(_root).Entries("Work")[0]);
        Assert.Equal("{\n\n}", Read(".zerus/saved-views.json"));
        Assert.Equal("Enter a view name.", Assert.Throws<NoteOperationException>(() => SavedViews.Save(_root, "Work", "  ", ViewMode.List, new CollectionLayout(), filters)).Message);
    }

    [Fact]
    public void FolderAndSmartCollectionMembershipHidesSubtypesAndFiltersTrashByOriginalPath()
    {
        var notes = new[]
        {
            Note("Work/A.md", "# A", 3),
            Note("Work/Sub/B.md", "# B", 2),
            Note("Work/Archived.md", "---\nzerus-archived: true\n---\n# Archived", 1),
            Note(".trash/Work/Old.md", "# Old", 4),
            Note("Pinned.md", "---\nzerus-pinned: true\n---\n# Pinned", 0),
        };
        var filters = new CollectionFilters(NoteSort.UpdatedDescending);
        string[] Paths(string destination, bool folder, bool hide = false, CollectionFilters? custom = null) =>
            CollectionMembership.Select(notes, destination, folder, custom ?? filters, hideSubtypes: hide).Select(note => note.Path).ToArray();
        Assert.Equal(["Work/A.md", "Work/Sub/B.md"], Paths("Work", true));
        Assert.Equal(["Work/A.md"], Paths("Work", true, hide: true));
        Assert.Equal(["Work/Archived.md"], Paths(CollectionMembership.Archive, false));
        Assert.Equal([".trash/Work/Old.md"], Paths(CollectionMembership.Trash, false));
        Assert.Equal([".trash/Work/Old.md"], Paths(CollectionMembership.Trash, false, custom: new CollectionFilters { Folders = ["Work"] }));
        Assert.Equal(["Pinned.md"], Paths(CollectionMembership.Pinned, false));
        Assert.Equal(["Pinned.md", "Work/A.md", "Work/Sub/B.md"], Paths(CollectionMembership.AllNotes, false));
    }

    // ---- Real Apple-written views (local only) ----

    [Fact]
    public void RealAppleViewsRoundTripByteForByteFromACopy()
    {
        const string vault = @"F:\iCloudDrive\Zerus\.zerus";
        Assert.SkipUnless(File.Exists(Path.Combine(vault, "views.json")), "No local Apple vault with saved views.");
        foreach (var name in new[] { "views.json", "saved-views.json" })
        {
            if (File.Exists(Path.Combine(vault, name)))
            {
                Directory.CreateDirectory(Full(".zerus"));
                File.Copy(Path.Combine(vault, name), Full(".zerus/" + name));
            }
        }
        var original = File.ReadAllBytes(Full(".zerus/views.json"));
        Assert.Equal(original, CollectionViews.Serialize(AppleJson.Parse(original)!, "views"));
        var views = CollectionViews.Load(_root);
        foreach (var owner in views.Owners.ToList())
        {
            // Re-saving each folder's decoded filters (and layout, where the
            // Mac stored one) leaves the file byte-identical.
            CollectionViews.SaveFilters(_root, owner, views.Filters(owner, NoteSort.CreatedDescending)!);
            Assert.Equal(original, File.ReadAllBytes(Full(".zerus/views.json")));
            var config = (Dictionary<string, object?>)views.Root[owner]!;
            if (config.ContainsKey("mode"))
            {
                CollectionViews.SaveView(_root, owner, views.Mode(owner)!.Value, views.Layout(owner)!);
                Assert.Equal(original, File.ReadAllBytes(Full(".zerus/views.json")));
            }
        }
        if (File.Exists(Full(".zerus/saved-views.json")))
        {
            var saved = File.ReadAllBytes(Full(".zerus/saved-views.json"));
            Assert.Equal(saved, CollectionViews.Serialize(AppleJson.Parse(saved)!, "saved views"));
            var snapshot = SavedViews.Load(_root);
            foreach (var owner in snapshot.Root.Keys.ToList())
            {
                foreach (var entry in SavedViews.Load(_root).Entries(owner))
                {
                    SavedViews.Rename(_root, owner, entry, entry.Name);
                    Assert.Equal(saved, File.ReadAllBytes(Full(".zerus/saved-views.json")));
                }
            }
        }
        // The real vault was only read.
        Assert.Equal(File.ReadAllBytes(Path.Combine(vault, "views.json")), original);
    }
}
