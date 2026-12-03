#pragma warning disable CA1861 // Fixture lists read like the Swift tests.
using System.Text;
using Zerus.Core.Tasks;

namespace Zerus.Core.Tests;

/// <summary>Tasks parity with native-ios/Sources/NativeTasks.swift,
/// NativeTaskDrafts.swift and native-macos/Sources/MacTask*.swift. Scenarios
/// port native-ios/Tests/NativeTaskPlanningTests.swift and
/// NativeTaskDraftsTests.swift; expected bytes are
/// <c>JSONSerialization</c>'s <c>[.prettyPrinted, .sortedKeys,
/// .withoutEscapingSlashes]</c> output.</summary>
public sealed class TaskTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);
    private const string Stamp = "2026-12-01T10:00:00Z";
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-tasks-{Guid.CreateVersion7()}");
    private readonly string _drafts;

    public TaskTests()
    {
        Directory.CreateDirectory(_root);
        _drafts = Path.Combine(_root, "_drafts");
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string TasksFile => Path.Combine(_root, ".zerus", "tasks.json");

    private void Write(string json)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(TasksFile)!);
        File.WriteAllBytes(TasksFile, Encoding.UTF8.GetBytes(json));
    }

    private byte[] Bytes() => File.ReadAllBytes(TasksFile);

    private string Text() => Encoding.UTF8.GetString(Bytes());

    private TaskData Change(TaskChange change) => TaskStore.Change(_root, change, Now, TimeZoneInfo.Utc);

    private void Refused(TaskChange change)
    {
        var before = File.Exists(TasksFile) ? Bytes() : null;
        Assert.Throws<NoteOperationException>(() => Change(change));
        Assert.Equal(before, File.Exists(TasksFile) ? Bytes() : null);
    }

    private static VaultTask Task(string json) => VaultTask.Decode(AppleJson.Parse(Encoding.UTF8.GetBytes(json)))!;

    [Fact]
    public void ListAndCategoryChangesPreserveForeignDataAndTasksAndMigrateLegacyArrays()
    {
        Write("""[{"category":"Work","foreign":{"preserve":true},"id":"a","title":"Keep"},"future record"]""");
        var saved = Change(new TaskChange.CreateList("work", "Projects"));
        Assert.Equal(2, saved.Records.Count);
        Assert.Single(saved.Tasks);
        Assert.NotNull(saved.Warning);
        Assert.Equal("future record", saved.Records[1]);
        Assert.Equal(["Work"], saved.Categories);
        // The migrated object retains legacy categories for the web client.
        Assert.Equal("""
            {
              "categoryOptions" : [
                "Work"
              ],
              "lists" : [
                {
                  "id" : "work",
                  "name" : "Projects"
                }
              ],
              "tasks" : [
                {
                  "category" : "Work",
                  "foreign" : {
                    "preserve" : true
                  },
                  "id" : "a",
                  "title" : "Keep"
                },
                "future record"
              ]
            }
            """, Text());

        saved = Change(new TaskChange.RenameList(null, "General", "Inbox"));
        var list = Assert.Single(saved.Lists);
        var task = saved.Tasks[0].Clone();
        task.ListId = list.Id;
        task.Date = "2026-11-07";
        task.DueDate = "2026-11-09";
        saved = Change(new TaskChange.Save(task));
        saved = Change(new TaskChange.AddCategory("Personal"));
        Assert.Equal(["Work", "Personal"], saved.Categories);
        var assigned = TaskViews.AssignedToList(saved.Tasks, list);
        saved = Change(new TaskChange.DeleteList(list, assigned));
        Assert.Empty(saved.Lists);
        Assert.Equal("", saved.Tasks[0].ListId);
        Assert.Equal("Inbox", saved.GeneralName);
        Assert.Equal("2026-11-07", saved.Tasks[0].Date);
        Assert.Equal("2026-11-09", saved.Tasks[0].DueDate);
        saved = Change(new TaskChange.DeleteCategory("work", new HashSet<string> { "a" }));
        Assert.Equal(["Personal"], saved.Categories);
        Assert.Equal("", saved.Tasks[0].Category);
        Assert.Equal("future record", saved.Records[1]);
        Assert.Equal($$"""
            {
              "categoryOptions" : [
                "Personal"
              ],
              "generalListName" : "Inbox",
              "lists" : [

              ],
              "tasks" : [
                {
                  "category" : null,
                  "date" : "2026-11-07",
                  "dueDate" : "2026-11-09",
                  "foreign" : {
                    "preserve" : true
                  },
                  "id" : "a",
                  "listId" : null,
                  "title" : "Keep",
                  "updatedAt" : "{{Stamp}}"
                },
                "future record"
              ]
            }
            """, Text());
        Assert.Equal(TaskStore.Encode(TaskStore.Load(_root).Object), Bytes());
        foreach (var name in new[] { " inbox ", "Personal\nTwo lines", "" })
        {
            Refused(new TaskChange.CreateList(Guid.NewGuid().ToString(), name));
        }
    }

    [Fact]
    public void StaleManagementReviewsAndUnsupportedCollectionsCannotDiscardNewAssignmentsOrMetadata()
    {
        Write("""{"categoryOptions":["Work"],"foreignEnvelope":{"keep":true},"lists":[{"foreign":17,"id":"list","name":"Original"}],"tasks":[{"category":"Work","id":"a","listId":"list","title":"First"}]}""");
        var list = TaskStore.Load(_root).Lists[0];
        Write("""{"categoryOptions":["Work"],"foreignEnvelope":{"keep":true},"lists":[{"foreign":17,"id":"list","name":"Original"}],"tasks":[{"category":"Work","id":"a","listId":"list","title":"First"},{"category":"work","id":"b","listId":"list","title":"Newly assigned"}]}""");
        Refused(new TaskChange.DeleteList(list, new HashSet<string> { "a" }));
        Refused(new TaskChange.DeleteCategory("Work", new HashSet<string> { "a" }));
        var renamed = Change(new TaskChange.RenameList(list, "Original", "Renamed"));
        Assert.Equal(new AppleJsonNumber("17"), renamed.Lists[0].Raw["foreign"]);
        Assert.Contains("""
              "foreignEnvelope" : {
                "keep" : true
              },
            """, Text(), StringComparison.Ordinal);
        Refused(new TaskChange.RenameList(list, "Original", "Stale rename"));
        Write("""{"categoryOptions":{"future":true},"lists":["future format"],"tasks":[]}""");
        Refused(new TaskChange.CreateList("new", "New"));
        Refused(new TaskChange.AddCategory("New"));
    }

    [Fact]
    public void UnsupportedTaskFieldsReplacementAndDeletedListAssignmentsLeaveOriginalBytesIntact()
    {
        const string initial = """{"createdAt":"2026-11-01T12:00:00Z","id":"a","title":"Original"}""";
        Write("""{"categoryOptions":["Research"],"lists":[{"id":"work","name":"Work"}],"tasks":[""" + initial + "]}");
        var baseline = TaskStore.Load(_root).Tasks[0];
        var edited = baseline.Clone();
        edited.Title = "Edited title";
        var malformed = new Dictionary<string, string>
        {
            ["completed"] = "1", ["priority"] = """{"future":true}""", ["date"] = "12", ["dueDate"] = "false", ["listId"] = """["future"]""",
            ["category"] = "12", ["linkedNoteIds"] = """["valid",1]""", ["createdAt"] = "12", ["completedAt"] = """["future"]""",
        };
        foreach (var (field, value) in malformed)
        {
            Write($$"""{"foreignEnvelope":42,"tasks":[{"createdAt":"2026-11-01T12:00:00Z","id":"a","title":"Original","{{field}}":{{value}}}]}""".Replace("\"createdAt\":\"2026-11-01T12:00:00Z\",\"id\":\"a\",\"title\":\"Original\",\"createdAt\":12", "\"createdAt\":12,\"id\":\"a\",\"title\":\"Original\"", StringComparison.Ordinal));
            var loaded = TaskStore.Load(_root);
            Assert.Empty(loaded.Tasks);
            Assert.NotNull(loaded.Warning);
            Refused(new TaskChange.Save(edited));
        }
        Write("""{"tasks":[{"createdAt":"2026-11-02T12:00:00Z","id":"a","title":"Original"}]}""");
        Refused(new TaskChange.Save(edited));
        Write("""{"categoryOptions":[],"lists":[],"tasks":[""" + initial + "]}");
        var list = baseline.Clone();
        list.ListId = "work";
        var category = baseline.Clone();
        category.Category = "Research";
        var created = VaultTask.Create("New task", "work");
        foreach (var task in new[] { list, category, created })
        {
            Refused(new TaskChange.Save(task));
        }
    }

    [Fact]
    public void TaskViewsUseScheduleRatherThanDeadlineAndCalendarBoundariesAcrossDST()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var now = DateTimeOffset.Parse("2026-11-05T08:30:00Z", System.Globalization.CultureInfo.InvariantCulture);
        VaultTask Make(string id, string title, string scheduled = "2026-11-05", string created = "2026-11-01T12:00:00Z", string? done = null) =>
            Task($$"""{"id":"{{id}}","title":"{{title}}","date":"{{scheduled}}","createdAt":"{{created}}","completed":{{(done is null ? "false" : "true")}},"completedAt":{{(done is null ? "null" : $"\"{done}\"")}},"category":"{{(id == "a" ? "work" : "Work")}}","priority":"{{(id == "b" ? "high" : "none")}}","listId":{{(id == "b" ? "\"projects\"" : "null")}}}""");
        var deadline = Make("c", "Deadline only", scheduled: "2026-11-04", created: "2026-11-05T12:00:00Z");
        deadline.DueDate = "2026-11-05";
        VaultTask[] tasks = [Make("a", "Zulu", created: "2026-11-03T12:00:00Z"), Make("b", "Alpha", created: "2026-11-04T12:00:00Z"), deadline,
            Make("d", "Boundary", done: "2026-10-29T07:00:00Z"), Make("e", "Old", done: "2026-10-29T06:59:59Z"), Make("f", "Unrecognized completion", done: "unsupported")];
        var culture = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        List<string> Ids(TaskQuery query) => query.Results(tasks, now, zone, culture).Select(task => task.Id).ToList();
        var query = new TaskQuery { View = TaskView.Today };
        Assert.Equal(["b", "a", "d"], Ids(query));
        query = query with { View = TaskView.All };
        Assert.Equal(["c", "b", "a", "d"], Ids(query));
        query = query with { View = TaskView.Completed, ShowOlderCompleted = true };
        Assert.Equal(["d", "e", "f"], Ids(query));
        query = query with { View = TaskView.All, ShowOlderCompleted = false, Sort = TaskSort.Title };
        Assert.Equal(["b", "c", "a", "d"], Ids(query));
        Assert.Equal(["a", "c", "b", "d"], Ids(query with { Sort = TaskSort.ReverseTitle }));
        Assert.Equal(["c", "b", "a", "d"], Ids(query with { Sort = TaskSort.RecentlyCompleted }));
        Assert.Equal(["a"], Ids(query with { Search = "zúl" }));
        query = query with { Category = "WORK", Priority = "high", List = "projects" };
        Assert.Equal(["b"], Ids(query));
        Assert.False(VaultTask.IsValidDay("2026-02-30"));
        Assert.True(VaultTask.IsValidDay("2028-02-29"));
        Assert.False(VaultTask.IsValidDay("2026-1-05"));
        Assert.Equal("2026-11-05", VaultTask.Day(now, zone));
        Assert.Equal(new Dictionary<string, int> { [""] = 2, ["projects"] = 1 }, TaskViews.PendingCounts(tasks));
    }

    [Fact]
    public void NewTasksEditsAndDeletesWriteAppleBytesAndMergeOtherEditors()
    {
        // No file yet: the new file must not have appeared meanwhile.
        var created = VaultTask.Create("Write report", now: Now, zone: TimeZoneInfo.Utc, id: "t1");
        var saved = Change(new TaskChange.Save(created));
        Assert.Equal($$"""
            {
              "tasks" : [
                {
                  "completed" : false,
                  "createdAt" : "{{Stamp}}",
                  "date" : "2026-12-01",
                  "id" : "t1",
                  "linkedNoteIds" : [

                  ],
                  "priority" : "none",
                  "title" : "Write report",
                  "updatedAt" : "{{Stamp}}"
                }
              ]
            }
            """, Text());

        // Two editors change different fields of the same baseline.
        var baseline = saved.Tasks[0];
        var title = baseline.Clone();
        title.Title = "A/B “quoted”";
        var priority = baseline.Clone();
        priority.Priority = "high";
        Change(new TaskChange.Save(title));
        var completed = baseline.Clone();
        completed.Completed = true;
        completed.LinkedNoteIds = ["note-id", "Work/Plan.md"];
        Change(new TaskChange.Save(priority));
        saved = Change(new TaskChange.Save(completed));
        Assert.Equal($$"""
            {
              "tasks" : [
                {
                  "completed" : true,
                  "completedAt" : "{{Stamp}}",
                  "createdAt" : "{{Stamp}}",
                  "date" : "2026-12-01",
                  "id" : "t1",
                  "linkedNoteIds" : [
                    "note-id",
                    "Work/Plan.md"
                  ],
                  "priority" : "high",
                  "title" : "A/B “quoted”",
                  "updatedAt" : "{{Stamp}}"
                }
              ]
            }
            """, Text());

        // The same field changed elsewhere: refused, the draft stays the caller's.
        var stale = baseline.Clone();
        stale.Title = "Stale";
        Assert.Equal("The task’s title changed in another editor. Your draft remains open; reload it before replacing that value.",
            Assert.Throws<NoteOperationException>(() => Change(new TaskChange.Save(stale))).Message);
        var invalid = saved.Tasks[0].Clone();
        invalid.DueDate = "2026-02-30";
        Refused(new TaskChange.Save(invalid));
        Refused(new TaskChange.Save(baseline, Delete: true));

        // Unchanged saves write nothing; reviewed deletes remove the record.
        var before = File.GetLastWriteTimeUtc(TasksFile);
        Change(new TaskChange.Save(saved.Tasks[0]));
        Assert.Equal(before, File.GetLastWriteTimeUtc(TasksFile));
        Change(new TaskChange.Save(saved.Tasks[0], Delete: true));
        Assert.Equal("""
            {
              "tasks" : [

              ]
            }
            """, Text());
    }

    [Fact]
    public void ValuesAppleWouldWriteDifferentlyAreRefused()
    {
        Write("""{"tasks":[{"id":"a","rank":0.1,"title":"A"}]}""");
        var task = TaskStore.Load(_root).Tasks[0].Clone();
        task.Title = "B";
        Assert.Contains("the number 0.1", Assert.Throws<NoteOperationException>(() => Change(new TaskChange.Save(task))).Message, StringComparison.Ordinal);
        Write("""{"tasks":[{"id":"a","title":"A"}],"Tasks":1}""");
        Refused(new TaskChange.AddCategory("Home"));
        Write("""{"tasks":[{"id":"a","title":"A"},{"id":"a","title":"A2"}]}""");
        Assert.Empty(TaskStore.Load(_root).Tasks);
        Write("not json");
        Assert.Throws<NoteOperationException>(() => TaskStore.Load(_root));
        Write("""{"items":[]}""");
        Assert.Equal("The tasks file uses an unsupported format. Its contents were preserved.", Assert.Throws<NoteOperationException>(() => TaskStore.Load(_root)).Message);
    }

    [Fact]
    public void DefaultListRenameAndListValidation()
    {
        Write("""{"generalListName":"  Inbox ","lists":[{"id":"w","name":"Work"},{"id":"","name":"Bad"}],"tasks":[]}""");
        var data = TaskStore.Load(_root);
        Assert.Equal("Inbox", data.GeneralName);
        Assert.Single(data.Lists);
        Refused(new TaskChange.CreateList("x", "Other"));
        Write("""{"generalListName":"Inbox","lists":[{"id":"w","name":"Work"}],"tasks":[]}""");
        Refused(new TaskChange.RenameList(null, "General", "Home"));
        Refused(new TaskChange.RenameList(null, "Inbox", "work"));
        Refused(new TaskChange.CreateList("x", "INBOX"));
        Change(new TaskChange.RenameList(null, "Inbox", "Home"));
        Assert.Equal("Home", TaskStore.Load(_root).GeneralName);
        var review = TaskViews.DeleteListReview(TaskStore.Load(_root), TaskStore.Load(_root).Lists[0]);
        Assert.Equal("0 tasks move to Home. Their supporting notes are kept.", review.Detail);
        Change(review.Change);
        Assert.Equal("""
            {
              "generalListName" : "Home",
              "lists" : [

              ],
              "tasks" : [

              ]
            }
            """, Text());
    }

    [Fact]
    public void SupportingNoteTokensPreferUniqueStableIdentities()
    {
        static ScannedNote Note(string path, string content) => new(null, path, path, path, content, false, false, "", 0, new());
        var plan = Note("Work/Plan.md", "---\nzerus-id: p1\n---\n# Plan\n");
        var copy = Note("Work/Copy.md", "---\nzerus-id: dup\n---\n# Copy\n");
        var other = Note("Other.md", "---\nzerus-id: dup\n---\n# Other\n");
        var trashed = Note(".trash/Work/Plan.md", "---\nzerus-id: p1\n---\n# Plan\n");
        ScannedNote[] notes = [plan, copy, other, trashed];
        Assert.Equal("p1", TaskNotes.Token(plan, notes));
        Assert.Equal("Work/Copy.md", TaskNotes.Token(copy, notes));
        Assert.Null(TaskNotes.Resolve("dup", notes));
        Assert.True(TaskNotes.IsLinked(plan, ["p1"], notes));
        Assert.Equal(["Work/Copy.md"], TaskNotes.Toggle(["p1"], plan, false, notes).Concat(TaskNotes.Toggle([], copy, true, notes)));
        Assert.Equal([plan, copy], TaskNotes.Candidates(notes, "", "Work"));
        Assert.Equal([other], TaskNotes.Candidates(notes, "oth", null));
    }

    [Fact]
    public void NotePickerFoldersLabelsAndListTaskCounts()
    {
        static ScannedNote Note(string path) => new(null, path, path, path, "# N\n", false, false, "", 0, new());
        ScannedNote[] notes = [Note("Root.md"), Note("Work/Deep/A.md"), Note("work2/B.md"), Note(".trash/Gone/C.md")];
        Assert.Equal(["Work", "Work/Deep", "work2"], TaskViews.NoteFolders(notes));
        Assert.Equal("Vault root", TaskViews.FolderLabel("Root.md"));
        Assert.Equal("Work/Deep", TaskViews.FolderLabel("Work/Deep/A.md"));
        // Every match is a candidate (no cap), filtered by exact folder.
        var many = Enumerable.Range(0, 30).Select(index => Note($"Inbox/N{index}.md")).ToArray();
        Assert.Equal(30, TaskNotes.Candidates(many, "", null).Count);
        Assert.Empty(TaskNotes.Candidates(many, "", ""));
        var tasks = new[] { ("", false), ("", true), ("work", false), ("work", true), ("work", true) }
            .Select(value =>
            {
                var task = VaultTask.Create("T", value.Item1);
                if (value.Item2) task.SetCompleted(true, DateTimeOffset.UtcNow);
                return task;
            }).ToList();
        var counts = TaskViews.TaskCounts(tasks);
        Assert.Equal(2, counts[""]);
        Assert.Equal(3, counts["work"]);
        Assert.Equal(1, TaskViews.PendingCounts(tasks)["work"]);
    }

    [Fact]
    public void TaskDraftRelaunchVaultIsolationCopyCommitAndExplicitDiscardUseActualPrivateFiles()
    {
        Write("""{"categoryOptions":["Research"],"lists":[{"id":"work","name":"Work"}],"tasks":[]}""");
        var untouched = Bytes();
        var vaultId = Guid.NewGuid().ToString();
        var store = new TaskDraftStore(_drafts, _root, vaultId);
        var task = VaultTask.Create("");
        var editing = new TaskDraftSession(task, store);
        editing.Edit(t => t.Title = "Recovered research");
        editing.Edit(t =>
        {
            t.ListId = "work";
            t.Category = "Research";
            t.Priority = "high";
            t.Date = "2026-11-07";
            t.DueDate = "2026-11-09";
            t.LinkedNoteIds = ["retained-unavailable-note"];
            t.Completed = true;
        });
        Assert.Null(editing.Issue);
        Assert.Equal(untouched, Bytes());
        var persisted = store.Records[0];
        Assert.True(File.Exists(store.FilePath(persisted)));
        var reopened = new TaskDraftStore(_drafts, _root, null);
        Assert.Equal(store.DirectoryPath, reopened.DirectoryPath);
        var relocated = Path.Combine(_root, "MovedVault");
        Directory.CreateDirectory(relocated);
        Assert.Equal(store.DirectoryPath, new TaskDraftStore(_drafts, relocated, vaultId).DirectoryPath);
        var otherRoot = Path.Combine(_root, "OtherVault");
        Directory.CreateDirectory(otherRoot);
        var other = new TaskDraftStore(_drafts, otherRoot, null);
        Assert.NotEqual(store.DirectoryPath, other.DirectoryPath);
        Assert.Empty(other.Records);

        // A different saved vault may reuse the old location and the same task ids.
        var privateBytes = File.ReadAllBytes(store.FilePath(persisted));
        var replacementId = Guid.NewGuid().ToString();
        var replacement = new TaskDraftStore(_drafts, _root, replacementId);
        var replacementForm = new TaskDraftSession(task, replacement);
        Assert.False(replacementForm.Recovered);
        Assert.Equal("", replacementForm.Task.Title);
        Assert.Empty(replacement.Records);
        Assert.Equal(privateBytes, File.ReadAllBytes(store.FilePath(persisted)));
        Assert.Equal("Recovered research", new TaskDraftSession(task, new TaskDraftStore(_drafts, relocated, vaultId)).Task.Title);

        var recovered = new TaskDraftSession(task, reopened);
        Assert.True(recovered.Recovered);
        Assert.True(AppleJson.Same(recovered.Task.Raw, editing.Task.DraftFields()));
        var copy = recovered.CopyIntent();
        Assert.NotEqual(task.Id, copy.Id);
        Assert.NotNull(copy.CompletedAt);
        var saved = TaskStore.Change(_root, new TaskChange.Save(copy));
        // Termination after the shared write, before removing the private draft.
        var interrupted = new TaskDraftSession(task, new TaskDraftStore(_drafts, _root, vaultId));
        var recognized = interrupted.CompletedCopy(saved.Tasks);
        Assert.Equal(copy.Id, recognized?.Id);
        interrupted.Committed(recognized!);
        reopened.Reload();
        Assert.Empty(reopened.Records);
        var actual = TaskStore.Load(_root);
        Assert.Equal([copy.Id], actual.Tasks.Select(t => t.Id));
        Assert.Equal(["retained-unavailable-note"], actual.Tasks[0].LinkedNoteIds);

        var baseline = actual.Tasks[0];
        var afterSave = Bytes();
        var discard = new TaskDraftSession(baseline, reopened, baseline);
        discard.Edit(t => t.Title = "Discard this change");
        Assert.Single(reopened.Records);
        discard.Discard();
        discard.Keep();
        Assert.Empty(reopened.Records);
        Assert.Equal(afterSave, Bytes());

        // Future or malformed draft files stay untouched.
        var future = Path.Combine(reopened.DirectoryPath, Guid.NewGuid().ToString().ToUpperInvariant() + ".json");
        var futureBytes = """{"version":99,"future":true}"""u8.ToArray();
        File.WriteAllBytes(future, futureBytes);
        reopened.Reload();
        Assert.Contains(future, reopened.Unreadable);
        Assert.Equal(futureBytes, File.ReadAllBytes(future));

        // A folder bound to two saved vaults is refused without changes.
        var independent = new TaskDraftSession(task, replacement);
        independent.Edit(t => t.Title = "Replacement vault draft");
        var independentBytes = File.ReadAllBytes(replacement.FilePath(independent.Record!));
        var descriptor = Path.Combine(replacement.DirectoryPath, "vault.json");
        Assert.StartsWith("{\n  \"roots\" : [\n    \"files:", File.ReadAllText(descriptor), StringComparison.Ordinal);
        var ambiguous = Encoding.UTF8.GetBytes($$"""{"roots":[],"vaultIDs":["{{replacementId}}","{{Guid.NewGuid()}}"],"version":1}""");
        File.WriteAllBytes(descriptor, ambiguous);
        Assert.Throws<NoteOperationException>(() => new TaskDraftStore(_drafts, _root, replacementId));
        Assert.Equal(ambiguous, File.ReadAllBytes(descriptor));
        Assert.Equal(independentBytes, File.ReadAllBytes(replacement.FilePath(independent.Record!)));
    }

    [Fact]
    public void ConcurrentDraftVersionsAndExternalTaskEditsPreserveBothIntentsAndForeignData()
    {
        Write("""{"foreignEnvelope":17,"tasks":[{"createdAt":"2026-11-01T12:00:00Z","foreign":{"original":true},"id":"a","priority":"none","title":"Original"}]}""");
        var baseline = TaskStore.Load(_root).Tasks[0];
        var store = new TaskDraftStore(_drafts, _root, null);
        var first = new TaskDraftSession(baseline, store, baseline);
        first.Edit(t => t.Title = "First window");
        var second = new TaskDraftSession(baseline, new TaskDraftStore(_drafts, _root, null), baseline);
        first.Edit(t => t.Title = "Newer first window");
        second.Edit(t => t.Title = "Second window");
        store.Reload();
        Assert.Equal(["Newer first window", "Second window"], store.Records.Select(r => r.Task.Title).Order(StringComparer.Ordinal));
        Assert.NotNull(second.Issue);
        var staleRecord = first.Record!;
        first.Edit(t => t.Priority = "high");
        Assert.False(store.Remove(staleRecord));

        Write("""{"foreignEnvelope":19,"tasks":[{"createdAt":"2026-11-01T12:00:00Z","foreign":{"external":true},"id":"a","priority":"low","title":"Original"}]}""");
        var current = TaskStore.Load(_root).Tasks[0];
        var recovered = new TaskDraftSession(baseline, store, current, second.Record);
        Assert.Equal("low", recovered.Task.Priority);
        var merged = TaskStore.Change(_root, new TaskChange.Save(recovered.Task));
        Assert.Equal("Second window", merged.Tasks[0].Title);
        Assert.Equal("low", merged.Tasks[0].Priority);
        Assert.True(AppleJson.Same(AppleJson.Parse("""{"external":true}"""u8.ToArray()), merged.Tasks[0].Raw["foreign"]));
        Assert.Equal(new AppleJsonNumber("19"), merged.Object["foreignEnvelope"]);
        recovered.Committed(merged.Tasks[0]);
        store.Reload();
        Assert.Equal(["Newer first window"], store.Records.Select(r => r.Task.Title));
        Refused(new TaskChange.Save(first.Task));
        store.Reload();
        Assert.Equal("high", store.Records[0].Task.Priority);

        // Changing a staged copy uses a fresh identity.
        var staged = first.CopyIntent();
        first.Edit(t => t.Title = "Changed copy intent");
        Assert.NotEqual(staged.Id, first.CopyIntent().Id);
        first.Edit(t => t.ListId = "deleted-list");
        Refused(new TaskChange.Save(first.CopyIntent()));
        Assert.Equal("deleted-list", store.Records[0].Task.ListId);
        Assert.Contains("\"title\" : \"Changed copy intent\"", first.Task.ShareDraft(), StringComparison.Ordinal);
    }

    /// <summary>Set ZERUS_TASKS_ROUNDTRIP to a real tasks.json to check, on a
    /// temporary copy, that loading and writing it again is byte-identical
    /// once in Apple's format, and that an edit changes only that task.</summary>
    [Fact]
    public void RealTasksFileRoundTrip()
    {
        var source = Environment.GetEnvironmentVariable("ZERUS_TASKS_ROUNDTRIP");
        if (string.IsNullOrEmpty(source) || !File.Exists(source))
        {
            return;
        }
        var original = File.ReadAllBytes(source);
        File.WriteAllBytes(Path.Combine(Directory.CreateDirectory(Path.Combine(_root, ".zerus")).FullName, "tasks.json"), original);
        var data = TaskStore.Load(_root);
        Assert.Null(data.Warning);
        Assert.True(data.Tasks.Count > 0);
        var canonical = TaskStore.Encode(data.Object);
        Assert.True(AppleJson.Same(AppleJson.Parse(canonical), data.Object));
        Assert.Equal(canonical, TaskStore.Encode(TaskStore.Load(_root).Object));
        // A no-op save leaves the file untouched.
        TaskStore.Change(_root, new TaskChange.Save(data.Tasks[0]));
        Assert.Equal(original, Bytes());
        var task = data.Tasks[0].Clone();
        task.Title += " (edited)";
        var saved = TaskStore.Change(_root, new TaskChange.Save(task), Now);
        var written = Bytes();
        Assert.Equal(TaskStore.Encode(TaskStore.Load(_root).Object), written);
        var expected = (Dictionary<string, object?>)AppleJson.Parse(original)!;
        var row = (Dictionary<string, object?>)((List<object?>)expected["tasks"]!)[0]!;
        row["title"] = task.Title;
        row["updatedAt"] = Stamp;
        Assert.Equal(TaskStore.Encode(expected), written);
        Assert.Equal(data.Tasks.Count, saved.Tasks.Count);
    }
}
