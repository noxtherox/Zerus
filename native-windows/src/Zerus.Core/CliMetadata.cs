using System.Text;

namespace Zerus.Core;

/// <summary>One note the CLI metadata preparation would change.</summary>
public sealed record CliMetadataNoteChange(string Path, string Before, string After);

/// <summary>
/// A reviewed CLI metadata preparation (macOS <c>MacCLIMetadataReview</c>):
/// every note's exact bytes, the planned changes, and the issues that block it.
/// </summary>
public sealed class CliMetadataReview
{
    internal CliMetadataReview(string root, List<FileChange> files, List<CliMetadataNoteChange> notes, List<string> issues, int scanned, int idsAdded, int keysRenamed, string? manifestBefore, string manifestAfter)
    {
        Root = root;
        Files = files;
        NoteChanges = notes;
        Issues = issues;
        NotesScanned = scanned;
        IdsAdded = idsAdded;
        KeysRenamed = keysRenamed;
        ManifestBefore = manifestBefore;
        ManifestAfter = manifestAfter;
    }

    public string Root { get; }
    internal List<FileChange> Files { get; }
    public IReadOnlyList<CliMetadataNoteChange> NoteChanges { get; }
    public IReadOnlyList<string> Issues { get; }
    public int NotesScanned { get; }
    public int IdsAdded { get; }
    public int KeysRenamed { get; }

    /// <summary><c>.zerus/vault.json</c> before (null when missing) and after.</summary>
    public string? ManifestBefore { get; }
    public string ManifestAfter { get; }
    public bool ManifestChanges => ManifestBefore != ManifestAfter;
    public bool CanApply => Issues.Count == 0;
}

/// <summary>
/// "Prepare note metadata" in Settings › CLI &amp; agents (macOS
/// <c>VaultFiles.cliMetadataReview</c>/<c>applyCLIMetadata</c>): plans stable
/// <c>zerus-id</c>s and renamed legacy <c>grimoire-*</c> keys with
/// <see cref="Metadata.PlanVaultMetadataMigration"/> (the Rust core planner),
/// marks <c>.zerus/vault.json</c> as using required IDs, and applies
/// everything in one journaled <see cref="VaultTransaction"/> only if no
/// file changed since the review. Note bodies and other properties are kept.
/// </summary>
public static class CliMetadata
{
    public const string ManifestPath = ".zerus/vault.json";
    private const string OutsideChange = "changed outside Zerus. No files were changed; reload and try again.";

    public static CliMetadataReview Prepare(string root)
    {
        FolderOperations.Recover(root);
        var files = new List<FileChange>();
        var inputs = new List<MigrationNoteInput>();
        var issues = new List<string>();
        foreach (var path in Vault.ListMarkdownPaths(root))
        {
            var bytes = File.ReadAllBytes(VaultTransaction.Full(root, path));
            string content;
            try
            {
                content = NoteEdit.Utf8.GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                issues.Add(path + ": is not a UTF-8 Markdown file.");
                files.Add(new FileChange(path, bytes, bytes));
                continue;
            }
            inputs.Add(new MigrationNoteInput(path, content, LegacyPinned: false, LegacyArchived: false));
            files.Add(new FileChange(path, bytes, bytes));
        }
        var plan = Metadata.PlanVaultMetadataMigration(inputs, tidyFlags: true);
        issues.AddRange(plan.Issues.Select(issue => issue.Path + ": " + issue.Message
            + (issue.RelatedPaths.Count > 0 ? " (" + string.Join(", ", issue.RelatedPaths) + ")" : string.Empty)));
        var notes = new List<CliMetadataNoteChange>();
        var renamed = 0;
        var added = 0;
        foreach (var note in plan.Notes)
        {
            // Shared CLI access needs the canonical lowercase hyphenated form (macOS check).
            if (note.Plan.Metadata.Id is { } id && !note.Plan.IdAdded && StoredId(note.Plan.NextContent) is { } stored && stored != id.ToString("D"))
            {
                issues.Add(note.Path + ": zerus-id must use a lowercase hyphenated UUID for shared CLI access. Resolve this ID and its existing links together before setup; no IDs were changed.");
                continue;
            }
            if (!note.Plan.Changed) continue;
            var index = files.FindIndex(file => file.Path == note.Path);
            var before = inputs.First(input => input.Path == note.Path).Content;
            files[index] = files[index] with { After = NoteEdit.Utf8.GetBytes(note.Plan.NextContent) };
            notes.Add(new CliMetadataNoteChange(note.Path, before, note.Plan.NextContent));
            renamed += note.Plan.LegacyKeysRenamed;
            if (note.Plan.IdAdded) added++;
        }
        var (manifestBefore, manifestAfter) = PreparedManifest(root);
        files.Add(new FileChange(ManifestPath, manifestBefore, manifestAfter));
        return new CliMetadataReview(root, files, notes, issues, inputs.Count, added, renamed,
            manifestBefore is null ? null : NoteEdit.Utf8.GetString(manifestBefore), NoteEdit.Utf8.GetString(manifestAfter));
    }

    /// <summary>Applies a review with no issues. Refuses when notes were added
    /// or removed, or any reviewed file changed since. <paramref name="validate"/>
    /// runs after every file was checked and before anything is written
    /// (<c>applyCLIMetadata</c>'s retained-draft checks).</summary>
    public static void Apply(CliMetadataReview review, Action? validate = null)
    {
        if (!review.CanApply)
        {
            throw new NoteOperationException("Resolve the blocked CLI metadata review before applying it.");
        }
        var reviewed = review.Files.Where(file => file.Path != ManifestPath).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
        var current = Vault.ListMarkdownPaths(review.Root);
        if (current.Count != reviewed.Count || !current.All(reviewed.Contains))
        {
            throw new NoteOperationException("Notes were added or removed after CLI metadata review. Review again.");
        }
        try
        {
            VaultTransaction.ApplyRecordingHistory(review.Root, review.Files, validate);
        }
        catch (NoteOperationException error) when (error.Message.Contains(OutsideChange, StringComparison.Ordinal))
        {
            throw new NoteOperationException(error.Message.Replace(OutsideChange, "changed after CLI metadata review. No metadata changes were applied; review again.", StringComparison.Ordinal));
        }
    }

    /// <summary>The <c>zerus-id</c> value as written (quotes removed).</summary>
    private static string? StoredId(string content)
    {
        foreach (var raw in content.TrimStart('﻿').Split('\n').Skip(1))
        {
            var line = raw.TrimEnd('\r');
            if (line == "---") break;
            if (!line.StartsWith(Metadata.ZerusIdKey + ":", StringComparison.Ordinal)) continue;
            var value = line[(Metadata.ZerusIdKey.Length + 1)..].Trim();
            var comment = value.IndexOf(" #", StringComparison.Ordinal);
            if (comment >= 0) value = value[..comment].TrimEnd();
            return value.Trim('"', '\'');
        }
        return null;
    }

    private static (byte[]? Before, byte[] After) PreparedManifest(string root)
    {
        var (_, before, after) = Manifest(root, prepared: true);
        return (before, after);
    }

    /// <summary>MacCLI <c>cliVaultManifest(prepared:)</c>: the vault identity
    /// in <c>.zerus/vault.json</c>, written like Foundation (pretty, sorted
    /// keys, <c>" : "</c>). A missing file gets a random UUID with
    /// <c>metadataVersion</c> 0 and <c>idsRequired</c> false; <paramref name="prepared"/>
    /// sets them to 1 and true. An existing file that needs no change is kept
    /// byte for byte, as are its unknown keys when it does.</summary>
    internal static (Guid Id, byte[]? Before, byte[] After) Manifest(string root, bool prepared)
    {
        var full = VaultTransaction.Full(root, ManifestPath);
        var before = File.Exists(full) ? File.ReadAllBytes(full) : null;
        Dictionary<string, object?> manifest;
        if (before is null)
        {
            manifest = new(StringComparer.Ordinal)
            {
                ["version"] = new AppleJsonNumber("1"),
                ["vaultId"] = Guid.NewGuid().ToString("D"),
                ["metadataVersion"] = new AppleJsonNumber("0"),
                ["idsRequired"] = false,
            };
        }
        else
        {
            try
            {
                manifest = AppleJson.Parse(before) as Dictionary<string, object?> ?? throw new NoteOperationException("The vault identity is unreadable. It was kept unchanged.");
            }
            catch (System.Text.Json.JsonException)
            {
                throw new NoteOperationException("The vault identity is unreadable. It was kept unchanged.");
            }
        }
        var version = (manifest.GetValueOrDefault("version") as AppleJsonNumber)?.Raw;
        var metadata = (manifest.GetValueOrDefault("metadataVersion") as AppleJsonNumber)?.Raw;
        if (version != "1" || manifest.GetValueOrDefault("vaultId") is not string text || !Guid.TryParseExact(text, "D", out var id)
            || metadata is not ("0" or "1") || manifest.GetValueOrDefault("idsRequired") is not bool required)
        {
            throw new NoteOperationException("The vault identity uses an unsupported format. It was kept unchanged.");
        }
        if (before is not null && (!prepared || (metadata == "1" && required)))
        {
            return (id, before, before);
        }
        if (prepared)
        {
            manifest["metadataVersion"] = new AppleJsonNumber("1");
            manifest["idsRequired"] = true;
        }
        try
        {
            return (id, before, NoteEdit.Utf8.GetBytes(AppleJson.Write(manifest, pretty: true, emptyContainers: true, fractions: false)));
        }
        catch (AppleJsonUnsupportedException)
        {
            throw new NoteOperationException("The vault identity uses an unsupported format. It was kept unchanged.");
        }
    }

    /// <summary><c>MacWorkspace.prepareCLIRegistration</c>'s
    /// <c>cliVaultManifest()</c>: the vault identity registration records,
    /// with the exact <c>.zerus/vault.json</c> bytes it was read from (null
    /// when missing) and will leave (a new Mac-format identity when missing).</summary>
    public static CliManifestChange RegistrationManifest(string root)
    {
        var (id, before, after) = Manifest(root, prepared: false);
        return new CliManifestChange(id, before, after);
    }

    /// <summary><c>commitCLIRegistration</c>: applies the reviewed identity as
    /// a journaled transaction; refuses when the file changed since review.</summary>
    public static void ApplyRegistrationManifest(string root, CliManifestChange manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        VaultTransaction.Apply(root, [new FileChange(ManifestPath, manifest.Before, manifest.After)]);
    }
}

/// <summary>A reviewed <c>.zerus/vault.json</c> identity (<c>MacCLIVaultManifest</c>).</summary>
public sealed record CliManifestChange(Guid Id, byte[]? Before, byte[] After)
{
    public bool Creates => Before is null;
}
