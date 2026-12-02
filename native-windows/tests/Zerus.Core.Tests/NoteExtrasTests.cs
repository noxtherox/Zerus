using Zerus.Core.Editing;

namespace Zerus.Core.Tests;

public sealed class NoteExtrasTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-extras-{Guid.CreateVersion7()}");

    public NoteExtrasTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void DuplicateKeepsTheBodyWithAFreshIdAndCopyName()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Work"));
        File.WriteAllText(Path.Combine(_root, "Work", "Plan.md"), "---\nzerus-id: old\nstatus: active\n---\n# Plan\r\n\r\nBody.\r\n");
        var copy = NoteOperations.DuplicateNote(_root, "Work/Plan.md");
        var again = NoteOperations.DuplicateNote(_root, "Work/Plan.md");
        Assert.Equal("Work/Plan copy.md", copy);
        Assert.Equal("Work/Plan copy 2.md", again);
        Assert.Matches("^---\nzerus-id: [0-9a-f-]{36}\n---\n# Plan\r\n\r\nBody.\r\n$", File.ReadAllText(Path.Combine(_root, "Work", "Plan copy.md")));
    }

    [Fact]
    public void BacklinksResolveAcrossTheVault()
    {
        void Note(string path, string text)
        {
            var full = Path.Combine(_root, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        Note("Work/Plan.md", "---\nzerus-id: abc\n---\n# Plan\n");
        Note("A.md", "See [[Plan]].\n");
        Note("B.md", "See [[zerus:abc|the plan]].\n");
        Note("C.md", "```\n[[Plan]]\n```\n");
        Note("D.md", "See [[Plan#Goals]].\n");
        Note("E.md", "[x](#zerus-note:Work%2FPlan.md%7Cx)\n");
        Note(".trash/F.md", "[[Plan]]\n");
        Note("G.md", "[[Other]]\n");
        var notes = Vault.Scan(_root);
        var found = new Backlinks().Find(notes, "Work/Plan.md").Select(note => note.Path).Order(StringComparer.Ordinal);
        Assert.Equal(["A.md", "B.md", "D.md", "E.md"], found);

        // A second note with the same title makes [[Plan]] ambiguous.
        Note("Other/Plan.md", "# Plan\n");
        Assert.Equal(["B.md", "E.md"], new Backlinks().Find(Vault.Scan(_root), "Work/Plan.md").Select(note => note.Path).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("Notes/Plan.md", "# Plan\n", "[[Plan]]")]
    [InlineData("Notes/Plan.md", "No heading\n", "[[Plan]]")]
    [InlineData("A.md", "# Q&A [draft]\n", "[Q\\&A \\[draft\\]](#zerus-note:Q%26A%20%5Bdraft%5D%7CQ%26A%20%5Bdraft%5D)")]
    public void NoteLinksMatchTheAppleFormat(string path, string content, string expected) =>
        Assert.Equal(expected, NoteOperations.NoteLink(path, content));

    [Theory]
    [InlineData("# Title\n\nTwo **bold** words and [a link](https://x.y).\n", 7)]
    [InlineData("- [ ] task one\n- item\n\n![image alt](a.png)\n", 3)]
    [InlineData("```\nlet x = 1\n```\n| A | B |\n|---|---|\n| c d | e |\n", 9)]
    [InlineData("See [[Note|the label]] here.\n", 4)]
    public void WordCountCountsVisibleWords(string markdown, int expected) =>
        Assert.Equal(expected, WordCount.Count(BlockDocument.Parse(markdown)));
}
