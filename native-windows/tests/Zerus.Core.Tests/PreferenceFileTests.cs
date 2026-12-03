namespace Zerus.Core.Tests;

/// <summary>Per-device preferences are never lost to a corrupt file, and
/// stored values are clamped like the Mac's validated preferences.</summary>
public sealed class PreferenceFileTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-prefs-{Guid.CreateVersion7()}");
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 10, 15, 30, TimeSpan.Zero);

    public PreferenceFileTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class Prefs
    {
        public int Width { get; set; }
    }

    private static Prefs? Parse(string text) =>
        System.Text.Json.JsonSerializer.Deserialize<Prefs>(text, System.Text.Json.JsonSerializerOptions.Web);

    [Fact]
    public void MissingFileUsesDefaultsWithoutAnIssue()
    {
        var read = PreferenceFile.Read(Path.Combine(_root, "settings.json"), Parse, Now);
        Assert.Null(read.Value);
        Assert.Null(read.Issue);
        Assert.False(read.SaveBlocked);
        Assert.Empty(Directory.GetFileSystemEntries(_root));
    }

    [Fact]
    public void ValidFileIsReadWithoutABackup()
    {
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, """{"width":85}""");
        var read = PreferenceFile.Read(path, Parse, Now);
        Assert.Equal(85, read.Value!.Width);
        Assert.Null(read.Issue);
        Assert.Single(Directory.GetFiles(_root));
    }

    [Theory]
    [InlineData("{ not json")]
    [InlineData("null")]
    [InlineData("")]
    public void UnreadableFileIsCopiedAsideAndKept(string content)
    {
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, content);
        var read = PreferenceFile.Read(path, Parse, Now);
        Assert.Null(read.Value);
        Assert.False(read.SaveBlocked);
        Assert.NotNull(read.BackupPath);
        Assert.StartsWith(path + ".unreadable-", read.BackupPath, StringComparison.Ordinal);
        Assert.Contains(read.BackupPath!, read.Issue, StringComparison.Ordinal);
        Assert.Equal(content, File.ReadAllText(read.BackupPath!));
        // The original stays until the app saves over it.
        Assert.Equal(content, File.ReadAllText(path));
    }

    [Fact]
    public void BackupNamesNeverOverwriteAnEarlierCopy()
    {
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, "{");
        var first = PreferenceFile.Read(path, Parse, Now).BackupPath!;
        File.WriteAllText(path, "[");
        var second = PreferenceFile.Read(path, Parse, Now).BackupPath!;
        Assert.NotEqual(first, second);
        Assert.Equal(first + "-2", second);
        Assert.Equal("{", File.ReadAllText(first));
        Assert.Equal("[", File.ReadAllText(second));
    }

    [Fact]
    public void FileThatCantBeCopiedBlocksSaving()
    {
        var path = Path.Combine(_root, "settings.json");
        File.WriteAllText(path, "{");
        // Hold the file without sharing so neither read nor copy succeeds.
        using var lockHandle = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var read = PreferenceFile.Read(path, Parse, Now);
        Assert.Null(read.Value);
        Assert.True(read.SaveBlocked);
        Assert.Null(read.BackupPath);
        Assert.Contains("won't be saved", read.Issue, StringComparison.Ordinal);
    }

    [Fact]
    public void ChoicesFallBackLikeTheMac()
    {
        int[] widths = [100, 85, 75, 60];
        Assert.Equal(75, PreferenceFile.Choice(75, widths, 100));
        Assert.Equal(100, PreferenceFile.Choice(0, widths, 100));
        Assert.Equal(100, PreferenceFile.Choice(-40, widths, 100));
        Assert.Equal(100, PreferenceFile.Choice(5000, widths, 100));
        string[] formats = ["DD/MM/YYYY", "MM/DD/YYYY"];
        Assert.Equal("MM/DD/YYYY", PreferenceFile.Choice("MM/DD/YYYY", formats, "DD/MM/YYYY"));
        Assert.Equal("DD/MM/YYYY", PreferenceFile.Choice("mm/dd/yyyy", formats, "DD/MM/YYYY"));
        Assert.Equal("DD/MM/YYYY", PreferenceFile.Choice(null, formats, "DD/MM/YYYY"));
    }

    [Fact]
    public void NearestMatchesMacTypography()
    {
        double[] heights = [1.2, 1.3, 1.4, 1.5, 1.6, 1.8, 2.0];
        Assert.Equal(1.5, PreferenceFile.Nearest(1.5, heights, 1.5));
        Assert.Equal(2.0, PreferenceFile.Nearest(9, heights, 1.5));
        Assert.Equal(1.2, PreferenceFile.Nearest(-3, heights, 1.5));
        Assert.Equal(1.8, PreferenceFile.Nearest(1.75, heights, 1.5));
        Assert.Equal(1.5, PreferenceFile.Nearest(double.NaN, heights, 1.5));
        Assert.Equal(1.5, PreferenceFile.Nearest(double.PositiveInfinity, heights, 1.5));
    }
}
