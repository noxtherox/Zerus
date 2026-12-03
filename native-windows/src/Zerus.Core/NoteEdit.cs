using System.Text;

namespace Zerus.Core;

public enum EditErrorKind
{
    Conflict,
    UnterminatedFrontmatter,
    InvalidKey,
    ReservedKey,
}

public sealed class EditException : Exception
{
    public EditException(EditErrorKind kind, string? key = null, string? expected = null, string? actual = null)
        : base(kind switch
        {
            EditErrorKind.Conflict => $"note changed since it was read (expected {expected}, found {actual})",
            EditErrorKind.UnterminatedFrontmatter => "frontmatter is not terminated; no property changes were made",
            EditErrorKind.InvalidKey => "invalid property name",
            EditErrorKind.ReservedKey => $"'{key}' is reserved for Zerus",
            _ => kind.ToString(),
        })
    {
        Kind = kind;
        Expected = expected;
        Actual = actual;
    }

    public EditErrorKind Kind { get; }
    public string? Expected { get; }
    public string? Actual { get; }
}

/// <summary>Port of <c>zerus-core/src/edit.rs</c>.</summary>
public static class NoteEdit
{
    /// <summary>UTF-8 without a byte-order mark; an existing BOM in the
    /// content string is written back as-is.</summary>
    internal static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public static bool IsReservedKey(string key) =>
        RustText.AsciiLower(key.Trim()).StartsWith("zerus-", StringComparison.Ordinal);

    private static (List<string> Lines, string Body, string Newline) FrontmatterParts(string content)
    {
        var prefix = Frontmatter.BomPrefixLength(content);
        var logical = content[prefix..];
        var newline = logical.StartsWith("---\r\n", StringComparison.Ordinal)
            || (!logical.StartsWith("---\n", StringComparison.Ordinal) && logical.Contains("\r\n", StringComparison.Ordinal))
            ? "\r\n"
            : "\n";
        if (!(logical.StartsWith("---\n", StringComparison.Ordinal) || logical.StartsWith("---\r\n", StringComparison.Ordinal)))
        {
            return ([], logical, newline);
        }
        var opening = (newline == "\r\n" ? 5 : 4) + prefix;
        var offset = opening;
        foreach (var line in RustText.SplitInclusive(content[opening..], '\n'))
        {
            var clean = line.TrimEnd('\r', '\n');
            offset += line.Length;
            if (clean.TrimEnd() is "---" or "...")
            {
                return (RustText.Lines(content[opening..(offset - line.Length)]), content[offset..], newline);
            }
        }
        throw new EditException(EditErrorKind.UnterminatedFrontmatter);
    }

    private static string ReplaceKey(string content, string key, string? value)
    {
        key = key.Trim();
        if (key.Length == 0 || key.IndexOfAny([':', '\n', '\r']) >= 0)
        {
            throw new EditException(EditErrorKind.InvalidKey);
        }
        var (lines, body, newline) = FrontmatterParts(content);
        var next = new List<string>();
        var skipIndented = false;
        foreach (var line in lines)
        {
            if (!RustText.StartsWithWhitespace(line))
            {
                skipIndented = RustText.SplitOnce(line, ':', out var candidate, out _)
                    && RustText.EqualsIgnoreAsciiCase(candidate.Trim(), key);
                if (skipIndented)
                {
                    continue;
                }
            }
            else if (skipIndented)
            {
                continue;
            }
            next.Add(line);
        }
        if (value is not null)
        {
            next.Add($"{key}: {value}");
        }
        var bom = content[..Frontmatter.BomPrefixLength(content)];
        if (next.Count == 0)
        {
            return bom + body;
        }
        return $"{bom}---{newline}{string.Join(newline, next)}{newline}---{newline}{body}";
    }

    public static string SetProperty(string content, string key, string? value)
    {
        if (IsReservedKey(key))
        {
            throw new EditException(EditErrorKind.ReservedKey, key);
        }
        return ReplaceKey(content, key, value);
    }

    /// <summary>Updates app-owned frontmatter while keeping the public property
    /// API from accepting reserved keys. Callers must provide a YAML-safe value.</summary>
    public static string SetReservedProperty(string content, string key, string? value)
    {
        if (!IsReservedKey(key))
        {
            throw new EditException(EditErrorKind.InvalidKey);
        }
        return ReplaceKey(content, key, value);
    }

    public static (string Content, Guid Id) EnsureNoteId(string content)
    {
        try
        {
            if (Metadata.ReadNoteMetadata(content).Id is { } existing)
            {
                return (content, existing);
            }
        }
        catch (MetadataException)
        {
            // Malformed reserved metadata is replaced below, as in the Rust core.
        }
        var id = Guid.NewGuid(); // Version 4, like the Apple apps' UUID().
        return (ReplaceKey(content, Metadata.ZerusIdKey, id.ToString("D")), id);
    }

    public static string SetNoteState(string content, bool? pinned, bool? archived)
    {
        var next = content;
        if (archived == true)
        {
            next = ReplaceKey(next, Metadata.ZerusPinnedKey, null);
        }
        else if (pinned is { } pin)
        {
            next = ReplaceKey(next, Metadata.ZerusPinnedKey, pin ? "true" : null);
        }
        if (archived is { } archive)
        {
            next = ReplaceKey(next, Metadata.ZerusArchivedKey, archive ? "true" : null);
        }
        return next;
    }

    /// <summary>Writes through a temporary sibling and an atomic replace. When
    /// <paramref name="expectedRevision"/> is set, refuses to overwrite a file
    /// that changed since it was read.</summary>
    public static string AtomicWrite(string path, string content, string? expectedRevision)
    {
        if (expectedRevision is not null)
        {
            var actual = Metadata.ContentRevision(VaultFiles.ReadText(path));
            if (actual != expectedRevision)
            {
                throw new EditException(EditErrorKind.Conflict, expected: expectedRevision, actual: actual);
            }
        }
        var parent = Path.GetDirectoryName(Path.GetFullPath(path))
            ?? throw new IOException("note has no parent");
        Directory.CreateDirectory(parent);
        var temporary = Path.Combine(parent, $".zerus-write-{Environment.ProcessId}-{Guid.CreateVersion7():D}");
        // MacAtomicFileWrite: a replaced note keeps its creation date.
        var created = VaultTransaction.CreationTime(path);
        try
        {
            File.WriteAllBytes(temporary, Utf8.GetBytes(content));
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
        VaultTransaction.RestoreCreationTime(path, created);
        return Metadata.ContentRevision(content);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
