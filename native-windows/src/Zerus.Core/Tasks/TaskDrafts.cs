using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Zerus.Core.Tasks;

/// <summary>A private, device-local task draft (<c>NativeTaskDraft</c>).</summary>
public sealed class TaskDraft
{
    internal TaskDraft(Guid id, DateTimeOffset date, VaultTask task, Dictionary<string, object?> seed, string? pendingCopyId, byte[] bytes)
    {
        Id = id;
        Date = date;
        Task = task;
        Seed = seed;
        PendingCopyId = pendingCopyId;
        Bytes = bytes;
    }

    public Guid Id { get; }
    public DateTimeOffset Date { get; }
    public VaultTask Task { get; }
    internal Dictionary<string, object?> Seed { get; }
    internal string? PendingCopyId { get; }
    internal byte[] Bytes { get; }

    public string Title => AppleText.TrimWhitespaceAndNewlines(Task.Title).Length == 0 ? "Untitled task" : Task.Title;
}

/// <summary>
/// Device-local task drafts (<c>NativeTaskDraftStore</c>). Each vault has a
/// folder under <paramref name="baseDirectory"/> (on Windows, for example
/// <c>%LOCALAPPDATA%\Zerus\WinUI\TaskDrafts</c>) identified by a
/// <c>vault.json</c> descriptor listing the vault's roots and saved vault
/// ids; each draft is <c>&lt;uuid&gt;.json</c>. Drafts are never written into
/// the vault. Files are replaced only when they still hold the bytes last
/// read, so two windows never overwrite each other's drafts.
/// </summary>
public sealed class TaskDraftStore
{
    private sealed class ChangedException : Exception;

    public TaskDraftStore(string baseDirectory, string vaultRoot, string? vaultId)
    {
        Directory.CreateDirectory(baseDirectory);
        var root = Identity(vaultRoot);
        var identifier = vaultId?.ToLowerInvariant();
        var matches = new List<(string Folder, Dictionary<string, object?> Descriptor)>();
        var unknown = false;
        foreach (var folder in Directory.GetDirectories(baseDirectory).Order(StringComparer.Ordinal))
        {
            var descriptor = ReadDescriptor(Path.Combine(folder, "vault.json"));
            if (descriptor is null || TaskData.Strings(descriptor.GetValueOrDefault("roots")) is not { } roots || TaskData.Strings(descriptor.GetValueOrDefault("vaultIDs")) is not { } ids)
            {
                if (Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    unknown = true;
                }
                continue;
            }
            var owners = ids.Select(id => id.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
            var matchesVault = identifier is not null ? owners.Contains(identifier) || owners.Count == 0 && roots.Contains(root) : roots.Contains(root);
            if (!matchesVault)
            {
                continue;
            }
            if (Integer(descriptor.GetValueOrDefault("version")) != 1)
            {
                throw new NoteOperationException("This vault’s task drafts use a newer format and were preserved. Share your task before closing until draft access is restored.");
            }
            if (owners.Count > 1)
            {
                throw new NoteOperationException("These task drafts identify several saved vaults. Their files are preserved without assigning them to a vault. Save or share your current task before closing.");
            }
            matches.Add((folder, descriptor));
        }
        if (matches.Count > 1)
        {
            throw new NoteOperationException("More than one task-draft folder identifies this vault. They were preserved without merging.");
        }
        if (matches.Count == 0 && unknown)
        {
            throw new NoteOperationException("Some task-draft folders could not be identified. Their files are preserved; share your task before closing until draft access is restored.");
        }
        DirectoryPath = matches.Count == 1 ? matches[0].Folder : Path.Combine(baseDirectory, Guid.NewGuid().ToString("D"));
        var value = matches.Count == 1 ? matches[0].Descriptor : new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["version"] = new AppleJsonNumber("1"),
            ["roots"] = new List<object?>(),
            ["vaultIDs"] = new List<object?>(),
        };
        value["roots"] = TaskData.Strings(value["roots"])!.Append(root).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Cast<object?>().ToList();
        value["vaultIDs"] = TaskData.Strings(value["vaultIDs"])!.Concat(identifier is null ? [] : [identifier]).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Cast<object?>().ToList();
        Directory.CreateDirectory(DirectoryPath);
        // [.prettyPrinted, .sortedKeys]: slashes are escaped here.
        var text = AppleJson.Write(value, pretty: true, emptyContainers: true, fractions: true).Replace("/", "\\/", StringComparison.Ordinal);
        WriteAtomic(Path.Combine(DirectoryPath, "vault.json"), Encoding.UTF8.GetBytes(text));
        Reload();
    }

    public string DirectoryPath { get; }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<TaskDraft> Records { get; private set; } = [];

    /// <summary>Draft files that could not be opened; they are preserved.</summary>
    public IReadOnlyList<string> Unreadable { get; private set; } = [];

    public string? Issue { get; private set; }

    /// <summary>The descriptor's root identity for a vault folder.</summary>
    public static string Identity(string root) =>
        "files:" + Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));

    public void Reload()
    {
        try
        {
            var records = new List<TaskDraft>();
            var unreadable = new List<string>();
            foreach (var file in Directory.GetFiles(DirectoryPath).Order(StringComparer.Ordinal))
            {
                if (Path.GetFileName(file) == "vault.json" || Path.GetExtension(file) != ".json")
                {
                    continue;
                }
                try
                {
                    records.Add(Decode(File.ReadAllBytes(file), file));
                }
                catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
                {
                    unreadable.Add(file);
                }
            }
            records.Sort((a, b) => a.Date != b.Date ? b.Date.CompareTo(a.Date) : string.CompareOrdinal(a.Id.ToString("D").ToUpperInvariant(), b.Id.ToString("D").ToUpperInvariant()));
            Records = records;
            Unreadable = unreadable;
            Issue = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Issue = "Task drafts could not be read: " + error.Message;
        }
    }

    public TaskDraft? Latest(string taskId) => Records.FirstOrDefault(record => record.Task.Id == taskId);

    public string FilePath(TaskDraft record) => DraftPath(record.Id);

    private string DraftPath(Guid id) => Path.Combine(DirectoryPath, id.ToString("D") + ".json");

    private static TaskDraft Decode(byte[] bytes, string file)
    {
        Dictionary<string, object?>? value;
        try
        {
            value = AppleJson.Parse(bytes) as Dictionary<string, object?>;
        }
        catch (JsonException)
        {
            value = null;
        }
        if (value is null || Integer(value.GetValueOrDefault("version")) != 1
            || value.GetValueOrDefault("id") is not string text || !Guid.TryParseExact(text, "D", out var id)
            || !Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "D", out var named) || named != id
            || value.GetValueOrDefault("task") is not Dictionary<string, object?> raw || value.GetValueOrDefault("seed") is not Dictionary<string, object?> seed
            || value.GetValueOrDefault("modified") is not AppleJsonNumber modified || !double.TryParse(modified.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) || !double.IsFinite(seconds)
            || !value.TryGetValue("baseline", out var baseline) || baseline is not (null or Dictionary<string, object?>)
            || VaultTask.Restore(raw, baseline as Dictionary<string, object?>) is not { } task
            || value.TryGetValue("pendingCopyID", out var pending) && !(pending is string copy && Guid.TryParseExact(copy, "D", out _)))
        {
            throw new NoteOperationException("Unsupported task draft.");
        }
        return new TaskDraft(id, DateTimeOffset.UnixEpoch.AddTicks((long)Math.Round(seconds * TimeSpan.TicksPerSecond)), task, seed, pending as string, bytes);
    }

    private void Replace(Guid id, byte[]? expected, byte[]? next)
    {
        var path = DraftPath(id);
        var current = System.IO.File.Exists(path) ? System.IO.File.ReadAllBytes(path) : null;
        if (current is null ? expected is not null : expected is null || !current.AsSpan().SequenceEqual(expected))
        {
            throw new ChangedException();
        }
        if (next is not null)
        {
            WriteAtomic(path, next);
        }
        else if (current is not null)
        {
            System.IO.File.Delete(path);
        }
    }

    /// <summary>Keeps <paramref name="task"/> as a draft, replacing
    /// <paramref name="previous"/>. If another window changed that draft,
    /// both are kept and <c>Forked</c> is true.</summary>
    public (TaskDraft Record, bool Forked) Keep(VaultTask task, IReadOnlyDictionary<string, object?> seed, TaskDraft? previous, string? pendingCopyId, DateTimeOffset? now = null)
    {
        var modified = (now ?? DateTimeOffset.UtcNow) - DateTimeOffset.UnixEpoch;
        byte[] Encoded(Guid id)
        {
            var value = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["version"] = new AppleJsonNumber("1"),
                ["id"] = id.ToString("D").ToUpperInvariant(),
                ["modified"] = new AppleJsonNumber(modified.TotalSeconds.ToString("R", CultureInfo.InvariantCulture)),
                ["task"] = task.DraftFields(),
                ["baseline"] = task.DraftBaseline(),
                ["seed"] = VaultTask.Copy(seed.ToDictionary(StringComparer.Ordinal)),
            };
            if (pendingCopyId is not null)
            {
                value["pendingCopyID"] = pendingCopyId;
            }
            try
            {
                return Encoding.UTF8.GetBytes(AppleJson.Write(value, pretty: true, emptyContainers: true, fractions: true));
            }
            catch (AppleJsonUnsupportedException error)
            {
                throw new NoteOperationException("This task draft contains " + error.Message + " and could not be kept. Save or share the task before closing.");
            }
        }
        var draftId = previous?.Id ?? Guid.NewGuid();
        var data = Encoded(draftId);
        var forked = false;
        try
        {
            Replace(draftId, previous?.Bytes, data);
        }
        catch (ChangedException)
        {
            draftId = Guid.NewGuid();
            data = Encoded(draftId);
            Replace(draftId, null, data);
            forked = true;
        }
        var record = Decode(data, DraftPath(draftId));
        Reload();
        return (record, forked);
    }

    /// <summary>Removes a draft; false (and nothing removed) when it changed
    /// since it was read.</summary>
    public bool Remove(TaskDraft record)
    {
        try
        {
            Replace(record.Id, record.Bytes, null);
            Reload();
            return true;
        }
        catch (ChangedException)
        {
            Reload();
            return false;
        }
    }

    private static Dictionary<string, object?>? ReadDescriptor(string path)
    {
        try
        {
            return System.IO.File.Exists(path) ? AppleJson.Parse(System.IO.File.ReadAllBytes(path)) as Dictionary<string, object?> : null;
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary><c>NativeHistory.integer</c>.</summary>
    internal static int? Integer(object? value) =>
        value is AppleJsonNumber number && double.TryParse(number.Raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
            && double.IsFinite(parsed) && parsed >= 0 && parsed < int.MaxValue && parsed == Math.Floor(parsed)
            ? (int)parsed
            : null;

    private static void WriteAtomic(string path, byte[] bytes)
    {
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            System.IO.File.WriteAllBytes(temporary, bytes);
            System.IO.File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            try
            {
                System.IO.File.Delete(temporary);
            }
            catch (IOException)
            {
            }
            throw;
        }
    }
}

/// <summary>Draft helpers on <see cref="VaultTask"/> (<c>NativeTaskDrafts.swift</c>).</summary>
public sealed partial class VaultTask
{
    private static readonly string[] Stamps = ["id", "createdAt", "updatedAt", "completedAt"];

    private HashSet<string> RecoveryKeys()
    {
        var changed = Baseline is { } base_
            ? Raw.Keys.Union(base_.Keys).Where(key => !FieldEqual(Raw, base_, key))
            : Raw.Keys;
        return EditableFields.Concat(Stamps).Concat(changed).ToHashSet(StringComparer.Ordinal);
    }

    internal Dictionary<string, object?> DraftFields()
    {
        var keys = RecoveryKeys();
        return Copy(Raw.Where(pair => keys.Contains(pair.Key)).ToDictionary(StringComparer.Ordinal));
    }

    internal Dictionary<string, object?>? DraftBaseline()
    {
        var keys = RecoveryKeys();
        return Baseline is null ? null : Copy(Baseline.Where(pair => keys.Contains(pair.Key)).ToDictionary(StringComparer.Ordinal));
    }

    /// <summary>Whether the form differs from what it was opened with.</summary>
    internal bool HasEdits(Dictionary<string, object?> seed)
    {
        if (Baseline is null && AppleText.TrimWhitespaceAndNewlines(Title).Length > 0)
        {
            return true;
        }
        var original = Baseline ?? seed;
        return Raw.Keys.Union(original.Keys).Except(Stamps).Any(key => !FieldEqual(Raw, original, key));
    }

    /// <summary>Whether <paramref name="current"/> already contains this draft's edits.</summary>
    internal bool AlreadySaved(VaultTask current)
    {
        if (Id != current.Id || !FieldEqual(Raw, current.Raw, "createdAt"))
        {
            return false;
        }
        var keys = Baseline is { } base_
            ? Raw.Keys.Union(base_.Keys).Except(Stamps).Where(key => !FieldEqual(Raw, base_, key))
            : Raw.Keys.Except(Stamps);
        return keys.All(key => FieldEqual(Raw, current.Raw, key));
    }

    /// <summary>Applies outside edits of fields this draft left unchanged.</summary>
    internal VaultTask Rebased(VaultTask? current)
    {
        if (Baseline is null || current is null || Id != current.Id || !FieldEqual(Baseline, current.Raw, "createdAt"))
        {
            return this;
        }
        var raw = Copy(Raw);
        var base_ = Copy(Baseline);
        foreach (var key in raw.Keys.Union(base_.Keys).Union(current.Raw.Keys).ToList())
        {
            if (FieldEqual(raw, base_, key))
            {
                Assign(raw, key, current.Raw);
                Assign(base_, key, current.Raw);
            }
        }
        return Restore(raw, base_) ?? this;
    }

    /// <summary>The draft as shareable JSON (<c>shareDraft</c>).</summary>
    public string ShareDraft()
    {
        try
        {
            return AppleJson.Write(new Dictionary<string, object?>(StringComparer.Ordinal) { ["task"] = Raw, ["original"] = Baseline }, pretty: true, emptyContainers: true, fractions: true);
        }
        catch (AppleJsonUnsupportedException)
        {
            return Title;
        }
    }
}

/// <summary>
/// An open task form whose edits are kept as a private draft
/// (<c>NativeTaskDraftSession</c>). Assign <see cref="Task"/> (or call
/// <see cref="Edit"/>) after every change; the draft is kept or removed
/// accordingly.
/// </summary>
public sealed class TaskDraftSession
{
    private VaultTask _task;
    private readonly Dictionary<string, object?> _seed;
    private string? _pendingCopyId;
    private bool _paused;

    public TaskDraftSession(VaultTask task, TaskDraftStore? store, VaultTask? canonical = null, TaskDraft? recovered = null, string? accessIssue = null)
    {
        Store = store;
        var record = recovered ?? store?.Latest(task.Id);
        _seed = record?.Seed is { } seed ? VaultTask.Copy(seed) : task.DraftFields();
        Record = record;
        _pendingCopyId = record?.PendingCopyId;
        Issue = accessIssue;
        if (record is not null)
        {
            _task = record.Task.Rebased(canonical).Clone();
            Recovered = true;
            if (canonical is not null && record.Task.AlreadySaved(canonical))
            {
                _task = canonical.Clone();
                Record = null;
                _pendingCopyId = null;
                Recovered = false;
                try
                {
                    if (store?.Remove(record) == false)
                    {
                        Issue = "A newer draft is still available in Drafts.";
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Issue = error.Message;
                }
            }
        }
        else
        {
            _task = task.Clone();
        }
    }

    public TaskDraftStore? Store { get; }
    public TaskDraft? Record { get; private set; }
    public string? Issue { get; private set; }
    public bool Recovered { get; private set; }

    /// <summary>Whether the form has unsaved edits.</summary>
    public bool Dirty => _task.HasEdits(_seed);

    /// <summary>The form's task. Returns a copy; assign to change it.</summary>
    public VaultTask Task
    {
        get => _task.Clone();
        set
        {
            var old = _task;
            _task = value.Clone();
            if (_paused)
            {
                return;
            }
            if (_task.Raw.Keys.Union(old.Raw.Keys).Except(["updatedAt", "completedAt"]).Any(key => !VaultTask.FieldEqual(_task.Raw, old.Raw, key)))
            {
                _pendingCopyId = null;
            }
            Keep();
        }
    }

    public void Edit(Action<VaultTask> change)
    {
        var task = Task;
        change(task);
        Task = task;
    }

    public void Keep()
    {
        if (_paused)
        {
            return;
        }
        if (Store is null)
        {
            Issue ??= "Task drafts are unavailable on this PC. Save or share this task before closing.";
            return;
        }
        try
        {
            if (Dirty || _pendingCopyId is not null)
            {
                var (record, forked) = Store.Keep(_task, _seed, Record, _pendingCopyId);
                Record = record;
                Issue = forked ? "Another window changed this draft. Both versions have been kept in Drafts." : null;
            }
            else if (Record is { } record)
            {
                if (Store.Remove(record))
                {
                    Record = null;
                    Issue = null;
                }
                else
                {
                    Record = null;
                    Issue = "A newer draft is still available in Drafts.";
                }
            }
        }
        catch (Exception error) when (error is NoteOperationException or IOException or UnauthorizedAccessException)
        {
            Issue = "Could not keep this task draft: " + error.Message;
        }
    }

    /// <summary>The task was saved: drop the draft and continue from <paramref name="saved"/>.</summary>
    public void Committed(VaultTask saved)
    {
        _paused = true;
        try
        {
            Issue = null;
            if (Record is { } record)
            {
                try
                {
                    if (Store?.Remove(record) == false)
                    {
                        Issue = "A newer draft is still available in Drafts.";
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Issue = error.Message;
                }
            }
            Record = null;
            _pendingCopyId = null;
            Recovered = false;
            Task = saved;
        }
        finally
        {
            _paused = false;
        }
    }

    public void Discard()
    {
        if (Record is { } record && Store?.Remove(record) == false)
        {
            throw new NoteOperationException("This draft changed in another window. Reopen Drafts before discarding it.");
        }
        Record = null;
        _paused = true;
    }

    /// <summary>A new task with this form's values, under an identity staged
    /// in the draft first so an interrupted save is recognised later.</summary>
    public VaultTask CopyIntent(DateTimeOffset? now = null, TimeZoneInfo? zone = null)
    {
        _pendingCopyId ??= Guid.NewGuid().ToString("D");
        Keep();
        if (Record is null || Record.PendingCopyId != _pendingCopyId)
        {
            throw new NoteOperationException("The copy could not be staged on this PC. Share this draft or restore draft access before saving a copy.");
        }
        var at = now ?? DateTimeOffset.UtcNow;
        var copy = VaultTask.Create(_task.Title, now: at, zone: zone);
        foreach (var key in _task.Raw.Keys.Where(key => key is not ("id" or "createdAt" or "updatedAt" or "completedAt")))
        {
            copy.Raw[key] = AppleJson.Clone(_task.Raw[key]);
        }
        if (_task.Completed)
        {
            copy.SetCompleted(true, at);
        }
        copy.Raw["id"] = _pendingCopyId;
        return copy;
    }

    /// <summary>The saved copy, when a staged copy already reached the vault.</summary>
    public VaultTask? CompletedCopy(IEnumerable<VaultTask> current) =>
        _pendingCopyId is null ? null : current.FirstOrDefault(candidate => candidate.Id == _pendingCopyId
            && VaultTask.EditableFields.All(key => VaultTask.FieldEqual(_task.Raw, candidate.Raw, key)));
}
