using System.Text;
using Zerus.Core.Links;

namespace Zerus.Core.Tests;

/// <summary>HTML preview review (port of MacHTMLPreviewDocument behaviour).</summary>
public sealed class HtmlPreviewTests
{
    private static HtmlPreviewDocument Doc(string html) => new(Encoding.UTF8.GetBytes(html));

    [Fact]
    public void PlainDocumentNeedsNoChoice()
    {
        var doc = Doc("<h1>Hi</h1><img src=\"pic.png\"><a href=\"https://example.com\">x</a>");
        Assert.False(doc.HasScripts);
        Assert.Empty(doc.Origins);
        Assert.False(doc.NeedsChoice);
    }

    [Fact]
    public void DetectsScriptsAndOrigins()
    {
        var doc = Doc("""
            <script src="https://CDN.example.com:443/lib.js"></script>
            <script type="application/ld+json">{}</script>
            <img srcset="//img.example.org/a.png 1x, http://other.test:8080/b.png 2x">
            <style>@import "https://fonts.example.net/x.css"; div{background:url(https://bg.example.com/i.png)}</style>
            <div onclick="go()"></div>
            <script>fetch('https://api.example.com/data')</script>
            """);
        Assert.True(doc.HasScripts);
        Assert.Equal(
            ["http://other.test:8080", "https://api.example.com", "https://bg.example.com", "https://cdn.example.com", "https://fonts.example.net", "https://img.example.org"],
            doc.Origins);
        Assert.True(doc.NeedsChoice);
        Assert.True(doc.FullReady);
    }

    [Fact]
    public void JsonScriptsAndJavascriptUrlsAreClassified()
    {
        Assert.False(Doc("<script type=\"application/json\">{}</script>").HasScripts);
        Assert.True(Doc("<a href=\"javascript:alert(1)\">x</a>").HasScripts);
    }

    [Fact]
    public void SafeRemovesRefreshAndDisablesScripts()
    {
        var doc = Doc("<meta http-equiv=\"refresh\" content=\"0;url=https://evil.test\"><p>Body</p>");
        var html = doc.IsolatedHtml(HtmlPreviewMode.Safe);
        Assert.DoesNotContain("refresh", html, StringComparison.Ordinal);
        Assert.Contains("script-src 'none'", html, StringComparison.Ordinal);
        Assert.Contains("<p>Body</p>", html, StringComparison.Ordinal);
    }

    [Fact]
    public void FullUsesSandboxedFrameAndReviewedOrigins()
    {
        var doc = Doc("<script src=\"https://cdn.example.com/a.js\"></script><p>\"x\" & y</p>");
        var html = doc.IsolatedHtml(HtmlPreviewMode.Full);
        Assert.Contains("sandbox=\"allow-scripts allow-downloads\"", html, StringComparison.Ordinal);
        Assert.Contains("connect-src https://cdn.example.com", html, StringComparison.Ordinal);
        Assert.Contains("srcdoc=\"&lt;script", html, StringComparison.Ordinal);
        Assert.Contains("&quot;x&quot; &amp; y", html, StringComparison.Ordinal);
        Assert.Throws<NoteOperationException>(() => doc.IsolatedHtml(HtmlPreviewMode.Link));
    }

    [Fact]
    public void RequestFilterFollowsMode()
    {
        var doc = Doc("<img src=\"https://img.example.com/a.png\">");
        Assert.False(doc.Allows("https://img.example.com/a.png", HtmlPreviewMode.Safe));
        Assert.True(doc.Allows("https://img.example.com/a.png", HtmlPreviewMode.Full));
        Assert.False(doc.Allows("https://img.example.com.evil.test/a.png", HtmlPreviewMode.Full));
        Assert.True(doc.Allows("data:image/png;base64,AA", HtmlPreviewMode.Safe));
        Assert.True(doc.Allows("https://preview.invalid/page.html", HtmlPreviewMode.Safe, "https://preview.invalid/page.html"));
        Assert.False(doc.Allows("about:blank", HtmlPreviewMode.Link));
    }

    [Fact]
    public void RefusesInvalidUtf8AndTooManyOrigins()
    {
        Assert.Throws<NoteOperationException>(() => new HtmlPreviewDocument([0xFF, 0xFE, 0x00]));
        var many = string.Concat(Enumerable.Range(0, 130).Select(index => $"<img src=\"https://h{index}.example.com/x.png\">"));
        var doc = Doc(many);
        Assert.False(doc.FullReady);
        Assert.Throws<NoteOperationException>(() => doc.IsolatedHtml(HtmlPreviewMode.Full));
        Assert.Contains("<img", doc.IsolatedHtml(HtmlPreviewMode.Safe), StringComparison.Ordinal);
    }
}
