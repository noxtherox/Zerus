namespace Zerus.Core.Export;

/// <summary><c>NativeExportFormat</c>: the formats the Export… sheet offers.</summary>
public enum ExportFormat
{
    Pdf,
    Docx,
    Html,
}

/// <summary><c>NativeExportStyle</c>.</summary>
[Flags]
public enum ExportStyle
{
    None = 0,
    Bold = 1,
    Italic = 2,
    Strike = 4,
    Code = 8,
    Underline = 16,
}

/// <summary><c>NativeExportRun</c>: styled text, or an image occurrence whose
/// <see cref="Text"/> is its caption (shown when the image is unavailable).</summary>
public sealed record ExportRun(string Text, ExportStyle Style = ExportStyle.None, string? Link = null)
{
    public string? Image { get; init; }
    public int? ImageWidth { get; init; }
    public int? ImageHeight { get; init; }
    public string? ImageTitle { get; init; }

    /// <summary>The occurrence's display size in pixels (<c>NativeImageMarkup.displaySize</c>).</summary>
    public (double Width, double Height) ImageSize(ExportImage image) =>
        ImageMarkup.DisplaySize(ImageWidth, ImageHeight, image.Width, image.Height);
}

/// <summary><c>NativeExportBlock</c>.</summary>
public abstract record ExportBlock;

public sealed record ExportParagraph(IReadOnlyList<ExportRun> Runs, int Heading = 0) : ExportBlock;

public sealed record ExportQuote(IReadOnlyList<ExportBlock> Children) : ExportBlock;

/// <summary>A bullet list when <see cref="Start"/> is null, else ordered.</summary>
public sealed record ExportList(int? Start, IReadOnlyList<ExportListItem> Items) : ExportBlock;

/// <summary><see cref="Checked"/> is null for an ordinary item, else a task.</summary>
public sealed record ExportListItem(bool? Checked, IReadOnlyList<ExportBlock> Blocks);

public sealed record ExportCode(string Text, string? Language) : ExportBlock;

/// <summary>Rows of cells of runs; the first row is the header. Alignments
/// are "left", "center" or "right".</summary>
public sealed record ExportTable(IReadOnlyList<IReadOnlyList<IReadOnlyList<ExportRun>>> Rows, IReadOnlyList<string> Alignments) : ExportBlock;

public sealed record ExportRule : ExportBlock;

/// <summary>An embedded local image: its original bytes (not re-encoded),
/// their media type, and its displayed pixel size (EXIF orientation applied).</summary>
public sealed record ExportImage(byte[] Bytes, string MediaType, string Extension, double Width, double Height);

public sealed record ExportProperty(string Name, string Value);

/// <summary><c>NativeExportDocument</c>: the semantic note every writer
/// renders, with the warnings collected while preparing it.</summary>
public sealed class ExportDocument
{
    public ExportDocument(string title, IReadOnlyList<ExportBlock> blocks, IReadOnlyList<ExportProperty>? properties = null)
    {
        Title = title;
        Blocks = [.. blocks];
        Properties = properties ?? [];
    }

    public string Title { get; }
    public List<ExportBlock> Blocks { get; }
    public IReadOnlyList<ExportProperty> Properties { get; }

    /// <summary>Embedded images by their reference exactly as written in the note.</summary>
    public Dictionary<string, ExportImage> Images { get; } = new(StringComparer.Ordinal);

    /// <summary>Sorted, distinct user-facing warnings.</summary>
    public List<string> Warnings { get; } = [];
}

/// <summary>A rendered export and the warnings to show next to it.</summary>
public sealed record ExportOutput<T>(T Content, IReadOnlyList<string> Warnings);
