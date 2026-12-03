namespace Zerus.Core;

/// <summary>A reviewed rewrite of the CLI's <c>vaults.json</c>
/// (<c>MacCLIRegistryReview</c>): the exact bytes it was planned from (null
/// when missing) and the bytes it will hold.</summary>
public sealed record VaultRegistryWrite(string Path, byte[]? Before, byte[] After);

/// <summary>
/// Port of <c>MacCLIVaultRegistry.prepare</c>/<c>apply</c>
/// (native-macos/Sources/MacCLISetup.swift). The registry is edited as a
/// <c>JSONSerialization</c> object so keys this app does not know (on the
/// file and on every row) are kept; the registered row gets a lowercase
/// <c>id</c>, its <c>name</c> and <c>path</c>; rows are sorted by name with
/// <c>localizedStandardCompare</c>; and the file is written pretty-printed
/// with sorted keys and unescaped slashes, byte for byte like the Mac.
/// </summary>
public static class VaultRegistryFile
{
    private const int Limit = 8 * 1024 * 1024;

    private static RegistryException Unsupported() => new("The CLI vault registry uses an unsupported format. It was kept unchanged.");

    /// <summary>The registry's bytes, or null when it does not exist.</summary>
    public static byte[]? Read(string path)
    {
        if (!File.Exists(path))
        {
            if (Directory.Exists(path))
            {
                throw new RegistryException("The CLI vault registry is not an ordinary file within the supported size. It was kept unchanged.");
            }
            return null;
        }
        if (new FileInfo(path).Length > Limit)
        {
            throw new RegistryException("The CLI vault registry is not an ordinary file within the supported size. It was kept unchanged.");
        }
        var bytes = File.ReadAllBytes(path);
        return bytes.Length > Limit ? throw new RegistryException("The CLI vault registry is too large. It was kept unchanged.") : bytes;
    }

    /// <summary><c>prepare(root:vaultID:name:makeDefault:)</c>: what
    /// registering <paramref name="root"/> as <paramref name="vaultId"/> writes.</summary>
    public static VaultRegistryWrite Prepare(string path, byte[]? before, Guid vaultId, string name, string root, bool makeDefault)
    {
        name = name.Trim();
        if (name.Length == 0 || name.Length > 250 || name.Any(char.IsControl))
        {
            throw new RegistryException("Use a vault name of 1–250 characters without control characters.");
        }
        Dictionary<string, object?> value;
        if (before is null)
        {
            value = new(StringComparer.Ordinal) { ["version"] = new AppleJsonNumber("1"), ["vaults"] = new List<object?>() };
        }
        else
        {
            try
            {
                value = AppleJson.Parse(before) as Dictionary<string, object?> ?? throw new RegistryException("The CLI vault registry is unreadable. It was kept unchanged.");
            }
            catch (System.Text.Json.JsonException)
            {
                throw new RegistryException("The CLI vault registry is unreadable. It was kept unchanged.");
            }
        }
        static Guid? Id(object? id) => id is string text && Guid.TryParseExact(text, "D", out var parsed) ? parsed : null;
        if ((value.GetValueOrDefault("version") as AppleJsonNumber)?.Raw != "1" || AppleJson.Objects(value.GetValueOrDefault("vaults")) is not { } rows
            || !rows.All(row => Id(row.GetValueOrDefault("id")) is not null && row.GetValueOrDefault("name") is string && row.GetValueOrDefault("path") is string)
            || rows.Select(row => Id(row["id"])).Distinct().Count() != rows.Count
            || (value.TryGetValue("defaultVaultId", out var current) && current is not null && Id(current) is null))
        {
            throw Unsupported();
        }
        var key = AsciiKey(name);
        if (rows.Any(row => Id(row["id"]) != vaultId && AsciiKey((string)row["name"]!) == key))
        {
            throw new RegistryException("Another registered vault already uses this name. Choose a different name.");
        }
        var index = rows.FindIndex(row => Id(row["id"]) == vaultId);
        var record = index >= 0 ? rows[index] : new Dictionary<string, object?>(StringComparer.Ordinal);
        record["id"] = vaultId.ToString("D");
        record["name"] = name;
        record["path"] = System.IO.Path.GetFullPath(root);
        if (index >= 0) rows[index] = record;
        else rows.Add(record);
        // Array.sort is not stable in Swift either; names are unique (ASCII-folded).
        rows.Sort((left, right) => Collections.CollectionText.StandardCompare(left.GetValueOrDefault("name") as string, right.GetValueOrDefault("name") as string));
        value["vaults"] = rows.Cast<object?>().ToList();
        if (makeDefault || value.GetValueOrDefault("defaultVaultId") is null)
        {
            value["defaultVaultId"] = vaultId.ToString("D");
        }
        try
        {
            return new VaultRegistryWrite(path, before, NoteEdit.Utf8.GetBytes(AppleJson.Write(value, pretty: true, emptyContainers: true, fractions: false)));
        }
        catch (AppleJsonUnsupportedException)
        {
            throw Unsupported();
        }
    }

    /// <summary><c>apply</c>: replaces the registry only while it still holds
    /// the reviewed bytes (a new registry is never written over one created
    /// meanwhile).</summary>
    public static void Apply(VaultRegistryWrite write)
    {
        ArgumentNullException.ThrowIfNull(write);
        var changed = new RegistryException("The CLI vaults.json registry changed after review. Refresh and register again; nothing was replaced.");
        if (!VaultTransaction.Same(Read(write.Path), write.Before))
        {
            throw changed;
        }
        var folder = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(write.Path))!;
        Directory.CreateDirectory(folder);
        var temporary = System.IO.Path.Combine(folder, ".zerus-registry-" + Guid.NewGuid().ToString("D").ToUpperInvariant());
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(write.After);
                stream.Flush(flushToDisk: true);
            }
            if (!VaultTransaction.Same(Read(write.Path), write.Before))
            {
                throw changed;
            }
            File.Move(temporary, write.Path, overwrite: write.Before is not null);
        }
        finally
        {
            VaultTransaction.TryDelete(temporary);
        }
    }

    private static string AsciiKey(string value) =>
        string.Create(value.Length, value, static (span, source) =>
        {
            for (var index = 0; index < source.Length; index++)
            {
                var character = source[index];
                span[index] = character is >= 'A' and <= 'Z' ? (char)(character + 32) : character;
            }
        });
}
