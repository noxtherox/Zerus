using Zerus.Core.Links.Files;

namespace Zerus.Core.Tests;

/// <summary>The Files collection's document rows (NativeFilesView, MacFileHubPane labels).</summary>
public sealed class FileHubRowsTests
{
    private static string Hub(string kind, string extra = "") =>
        "---\nzerus-file-id: f\nzerus-file-name: Report.pdf\nzerus-file-kind: " + kind + "\n" + extra + "---\n# Notes\n";

    [Fact]
    public void DescribesEachConnectionAndLocation()
    {
        Assert.Equal(new FileHubRow("Report.pdf", "Vault copy", "Files", false),
            FileHubRows.Describe(".zerus/files/report.md", Hub("vault", "zerus-file-path: .zerus/attachments/x/Report.pdf\nzerus-file-managed: true\n")));
        Assert.Equal(new FileHubRow("Report.pdf", "Vault file connection", "Projects › Q4", false),
            FileHubRows.Describe("Projects/Q4/report.md", Hub("vault", "zerus-file-path: Docs/Report.pdf\n")));
        Assert.Equal(new FileHubRow("Report.pdf", "Folder connection", "Vault root", false),
            FileHubRows.Describe("report.md", Hub("location", "zerus-file-location: loc\nzerus-file-path: a/Report.pdf\n")));
        Assert.Equal(new FileHubRow("Report.pdf", "Original connection on this PC", "Trash", false),
            FileHubRows.Describe(".trash/.zerus/files/report.md", Hub("local")));
    }

    [Fact]
    public void KeepsUnreadableFileNotesAndSkipsOrdinaryNotes()
    {
        // In .zerus/files without readable connection fields: preserved.
        Assert.Equal(new FileHubRow(FileHubRows.NeedsAttention, "Preserved metadata", "Files", true),
            FileHubRows.Describe(".zerus/files/broken.md", "---\nzerus-file-id: f\nzerus-file-kind: nowhere\n---\n# Broken\n"));
        Assert.Null(FileHubRows.Describe("Projects/Plain.md", "# Plain\n"));
        Assert.Null(FileHubRows.Describe(".zerus/links/link.md", "---\nzerus-link-id: l\n---\n# Link\n"));
    }
}
