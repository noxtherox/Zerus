namespace Zerus.Core.Search;

/// <summary>
/// The vault file formats whose text Search Everything indexes
/// (<c>MacFileSearchIndex.readable</c>): plain text and source formats and
/// PDF. RTF is listed by the Mac but not extracted yet, so it stays
/// filename-only with its own reason; every other format is filename-only.
/// </summary>
public static class FileSearchFormats
{
    private static readonly HashSet<string> Readable = new(StringComparer.Ordinal)
    {
        "pdf", "txt", "text", "csv", "tsv", "json", "jsonl", "xml", "html", "htm", "css", "js", "jsx", "ts", "tsx", "swift", "py", "rs", "go", "java",
        "c", "h", "cpp", "hpp", "m", "mm", "sql", "sh", "zsh", "bash", "yaml", "yml", "toml", "ini", "log", "rtf", "tex", "rst", "md", "markdown",
    };

    /// <summary>The lowercased extension without its dot ("" when there is none), like <c>pathExtension.lowercased()</c>.</summary>
    public static string Extension(string path)
    {
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        var dot = name.LastIndexOf('.');
        return dot <= 0 || dot == name.Length - 1 ? string.Empty : name[(dot + 1)..].ToLowerInvariant();
    }

    /// <summary>Why the file is indexed by name only (the full "Filename only: …"
    /// message), or null when its text can be read.</summary>
    public static string? FilenameOnly(string path) => Extension(path) switch
    {
        var extension when !Readable.Contains(extension) => "Filename only: content search is not available for this format.",
        "rtf" => "Filename only: rich text document extraction is not available yet.",
        _ => null,
    };

    /// <summary>The file's text comes from its PDF pages.</summary>
    public static bool IsPdf(string path) => Extension(path) == "pdf";
}
