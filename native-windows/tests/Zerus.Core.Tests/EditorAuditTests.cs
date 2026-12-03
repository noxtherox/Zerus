using System.Text;
using Zerus.Core.Editing;
using Zerus.Core.Export;

namespace Zerus.Core.Tests;

/// <summary>Rich copy, source mode, the code sheet and SVG images.</summary>
public sealed class EditorAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "zerus-audit-" + Guid.NewGuid().ToString("N"));

    public EditorAuditTests() => Directory.CreateDirectory(Path.Combine(_root, "assets"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void RichCopyHasHtmlAndRtfWithFormattingAndImages()
    {
        // A 1×1 PNG.
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");
        File.WriteAllBytes(Path.Combine(_root, "assets", "dot.png"), png);
        File.WriteAllText(Path.Combine(_root, "Note.md"), "# Note\n");
        var rich = ClipboardExport.Render(_root, "Note.md", "## Plan\n\nSome **bold** and [a link](https://e.com) ünï.\n\n- one\n- two\n\n| a | b |\n|---|---|\n| 1 | 2 |\n\n![dot](assets/dot.png)\n");
        Assert.NotNull(rich);
        Assert.Contains("<h2>Plan</h2>", rich.Html, StringComparison.Ordinal);
        Assert.Contains("<strong>bold</strong>", rich.Html, StringComparison.Ordinal);
        Assert.Contains("<a href=\"https://e.com\"", rich.Html, StringComparison.Ordinal);
        Assert.Contains("<li>", rich.Html, StringComparison.Ordinal);
        Assert.Contains("<table>", rich.Html, StringComparison.Ordinal);
        Assert.Contains("data:image/png;base64,", rich.Html, StringComparison.Ordinal);
        Assert.DoesNotContain("<html", rich.Html, StringComparison.Ordinal);
        Assert.StartsWith(@"{\rtf1", rich.Rtf, StringComparison.Ordinal);
        Assert.Contains(@"{\b bold}", rich.Rtf, StringComparison.Ordinal);
        Assert.Contains(@"HYPERLINK ""https://e.com""", rich.Rtf, StringComparison.Ordinal);
        Assert.Contains(@"\u252?", rich.Rtf, StringComparison.Ordinal);
        Assert.Contains(@"\trowd", rich.Rtf, StringComparison.Ordinal);
        Assert.Contains(@"\pngblip", rich.Rtf, StringComparison.Ordinal);
        Assert.Contains(Convert.ToHexString(png), rich.Rtf, StringComparison.Ordinal);
        Assert.True(Balanced(rich.Rtf));
    }

    /// <summary>Unescaped RTF groups open and close in order.</summary>
    private static bool Balanced(string rtf)
    {
        var depth = 0;
        for (var i = 0; i < rtf.Length; i++)
        {
            if (rtf[i] == '\\') i++;
            else if (rtf[i] == '{') depth++;
            else if (rtf[i] == '}' && --depth < 0) return false;
        }
        return depth == 0;
    }

    [Fact]
    public void ALeadingRuleIsNotFrontMatter()
    {
        File.WriteAllText(Path.Combine(_root, "Note.md"), "x");
        var rich = ClipboardExport.Render(_root, "Note.md", "---\n\nAfter the rule\n");
        Assert.NotNull(rich);
        Assert.Contains("<hr />", rich.Html, StringComparison.Ordinal);
        Assert.Contains("After the rule", rich.Html, StringComparison.Ordinal);
    }

    [Fact]
    public void SourceModeReplacesTheBodyOrTheWholeFile()
    {
        var document = BlockDocument.Parse("---\ntags: [a]\n---\n# Title\n\nText\n");
        Assert.Equal("# Title\n\nText\n", document.Body);
        document.RecordChange(ChangeKind.Structure, new CaretTarget(0, 0), DateTimeOffset.UtcNow);
        document.SetSource("# Title\n\nNew **text**\n", full: false);
        Assert.Equal("---\ntags: [a]\n---\n# Title\n\nNew **text**\n", document.Serialize());
        document.SetSource("---\ntags: [b]\n---\nBody\n", full: true);
        Assert.Equal("---\ntags: [b]\n---\nBody\n", document.Serialize());
        Assert.NotNull(document.Undo(new CaretTarget(0, 0)));
        Assert.EndsWith("# Title\n\nText\n", document.Serialize(), StringComparison.Ordinal);
    }

    [Fact]
    public void TheCodeSheetSavesCodeAndLanguageTogether()
    {
        var document = BlockDocument.Parse("Intro\n```js\nlet a;\n```\nAfter\n");
        Assert.True(document.ReplaceCode(1, "let b;\nlet c;", "ts"));
        Assert.Equal("Intro\n```ts\nlet b;\nlet c;\n```\nAfter\n", document.Serialize());
        // A line that would close the fence lengthens it.
        Assert.True(document.ReplaceCode(1, "before\n```\nafter", "md"));
        Assert.Equal("Intro\n````md\nbefore\n```\nafter\n````\nAfter\n", document.Serialize());
        // An info string with a backtick needs a tilde fence.
        Assert.True(document.ReplaceCode(1, "x", "a`b"));
        Assert.Equal("Intro\n~~~~a`b\nx\n~~~~\nAfter\n", document.Serialize());
        var indented = BlockDocument.Parse("Text\n\n    old code\n\nMore\n");
        Assert.True(indented.ReplaceCode(2, "new code", "py"));
        Assert.Contains("```py\nnew code\n```", indented.Serialize(), StringComparison.Ordinal);
    }

    [Fact]
    public void SvgImagesAreRecognisedAndSized()
    {
        static byte[] B(string text) => Encoding.UTF8.GetBytes(text);
        Assert.True(SvgImage.IsSvg(B("<?xml version=\"1.0\"?>\n<!-- c -->\n<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"40\" height=\"20\"></svg>")));
        Assert.False(SvgImage.IsSvg(B("<html><svg></svg></html>")));
        Assert.Equal((40.0, 20.0), SvgImage.Size(B("<svg width=\"40px\" height=\"20\"></svg>")));
        Assert.Equal((200.0, 100.0), SvgImage.Size(B("<svg viewBox=\"0 0 200 100\"></svg>")));
        Assert.Equal((50.0, 25.0), SvgImage.Size(B("<svg width=\"50\" viewBox=\"0 0 200 100\"></svg>")));
        Assert.Equal((300.0, 150.0), SvgImage.Size(B("<svg></svg>")));
        Assert.Null(SvgImage.Size(B("<svg width=\"20000\" height=\"10\"></svg>")));
    }
}
