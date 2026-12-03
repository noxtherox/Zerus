using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Links;

/// <summary>How an HTML document is previewed (<c>MacHTMLPreviewMode</c>).</summary>
public enum HtmlPreviewMode
{
    /// <summary>Only link the file; nothing is rendered.</summary>
    Link,
    /// <summary>Rendered with scripts and every external resource disabled.</summary>
    Safe,
    /// <summary>Scripts allowed in an opaque sandboxed frame; external requests only to the reviewed origins.</summary>
    Full,
}

/// <summary>
/// An HTML document reviewed for preview (port of <c>MacHTMLPreviewDocument</c>,
/// native-macos/Sources/MacHTMLPreview.swift): detects scripts and the
/// external origins it loads from, and builds the isolated page shown for
/// <see cref="HtmlPreviewMode.Safe"/> or <see cref="HtmlPreviewMode.Full"/>
/// under a Content-Security-Policy. The app additionally blocks every
/// request <see cref="Allows"/> refuses (WebKit content rules on the Mac).
/// </summary>
public sealed partial class HtmlPreviewDocument
{
    public const int Maximum = 10 * 1024 * 1024;
    public const int MaximumFullOrigins = 128;
    private static readonly UTF8Encoding Strict = new(false, true);

    private readonly string _safeSource;

    public string Source { get; }

    /// <summary>SHA-256 of the file's bytes; a Full approval is tied to it.</summary>
    public string Fingerprint { get; }

    public bool HasScripts { get; }

    /// <summary>The http(s) origins the document references, sorted.</summary>
    public IReadOnlyList<string> Origins { get; }

    public bool NeedsChoice => HasScripts || Origins.Count > 0;

    public bool FullReady => Origins.Count <= MaximumFullOrigins;

    public IReadOnlyList<string> Domains => Origins.Select(origin => new Uri(origin).Host).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();

    /// <summary>Reads and reviews an HTML file (UTF-8, at most 10 MB).</summary>
    public static HtmlPreviewDocument Load(string path)
    {
        var info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new NoteOperationException("The HTML document is unavailable.");
        }
        if (info.Length > Maximum)
        {
            throw new NoteOperationException("This HTML file exceeds the 10 MB preview limit. Use Only link or Open externally.");
        }
        return new HtmlPreviewDocument(File.ReadAllBytes(path));
    }

    public HtmlPreviewDocument(byte[] bytes)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        string source;
        try
        {
            source = bytes.Length > Maximum ? throw new DecoderFallbackException() : Strict.GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            throw new NoteOperationException("HTML preview requires a UTF-8 file of at most 10 MB. Use Only link or Open externally for this file.");
        }
        if (source.Length > 0 && source[0] == '﻿')
        {
            source = source[1..];
        }
        Source = source;
        Fingerprint = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var scanner = new Scanner();
        var origins = new SortedSet<string>(StringComparer.Ordinal);
        var scripts = false;
        void Add(string? text)
        {
            if (text is not null && Origin(text) is { } origin) origins.Add(origin);
        }
        foreach (Match match in scanner.Matches(ScriptTag(), source))
        {
            var attributes = match.Groups[1].Value;
            var type = scanner.Attribute("type", attributes)?.ToLowerInvariant();
            if (type is not ("application/json" or "application/ld+json"))
            {
                scripts = true;
                Add(scanner.Attribute("src", attributes));
            }
        }
        foreach (Match match in scanner.Matches(ResourceTag(), source))
        {
            var attributes = match.Groups[1].Value;
            foreach (var name in new[] { "src", "poster", "href", "data" })
            {
                Add(scanner.Attribute(name, attributes));
            }
            if (scanner.Attribute("srcset", attributes) is { } srcset)
            {
                foreach (var item in srcset.Split(','))
                {
                    Add(item.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault());
                }
            }
        }
        foreach (var pattern in new[] { CssUrl(), ScriptFetch() })
        {
            foreach (Match match in scanner.Matches(pattern, source))
            {
                Add(match.Groups[1].Value + match.Groups[2].Value);
            }
        }
        if (scanner.Matches(InlineHandler(), source).Count > 0)
        {
            scripts = true;
        }
        var safe = new StringBuilder(source);
        foreach (var match in scanner.Matches(MetaRefresh(), source).Cast<Match>().Reverse())
        {
            safe.Remove(match.Index, match.Length);
        }
        _safeSource = safe.ToString();
        Origins = origins.ToList();
        HasScripts = scripts;
    }

    /// <summary><c>MacHTMLPreviewDocument.origin</c>: the scheme://host[:port]
    /// of an http(s) URL (protocol-relative URLs count as https), else null.</summary>
    public static string? Origin(string text)
    {
        text = AppleText.TrimWhitespaceAndNewlines(text);
        if (text.StartsWith("//", StringComparison.Ordinal))
        {
            text = "https:" + text;
        }
        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https") || uri.Host.Length == 0)
        {
            return null;
        }
        var port = uri.IsDefaultPort ? string.Empty : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return uri.Scheme + "://" + uri.Host.ToLowerInvariant() + port;
    }

    /// <summary>The page shown for <paramref name="mode"/>: Safe embeds the
    /// document (meta refresh removed) under a policy without scripts or
    /// external loads; Full puts it in an opaque sandboxed <c>srcdoc</c>
    /// frame whose scripts may reach only the reviewed origins.</summary>
    public string IsolatedHtml(HtmlPreviewMode mode)
    {
        if (mode == HtmlPreviewMode.Link || (mode == HtmlPreviewMode.Full && !FullReady))
        {
            throw new NoteOperationException("This file has too many external origins for Full preview. Choose Safe preview or Only link.");
        }
        var full = mode == HtmlPreviewMode.Full;
        var allowed = full ? string.Join(' ', Origins) : string.Empty;
        string List(string directive, string @base = "") => directive + " " + string.Join(' ', new[] { @base, allowed }.Where(part => part.Length > 0));
        var policy = string.Join("; ", new[]
        {
            "default-src 'none'",
            full ? List("script-src", "'unsafe-inline' 'unsafe-eval' blob:") : "script-src 'none'",
            full && allowed.Length > 0 ? List("connect-src") : "connect-src 'none'",
            List("img-src", "data: blob:"), List("media-src", "data: blob:"), List("style-src", "'unsafe-inline'"), List("font-src", "data:"),
            full ? List("frame-src", "about: data: blob:") : "frame-src 'none'",
            full ? "worker-src blob:" : "worker-src 'none'",
            "object-src 'none'", "base-uri 'none'", "form-action 'none'",
        });
        var head = "<!doctype html><html><head><meta charset=\"utf-8\"><meta http-equiv=\"Content-Security-Policy\" content=\"" + Escaped(policy) + "\"><meta name=\"referrer\" content=\"no-referrer\">";
        if (mode == HtmlPreviewMode.Safe)
        {
            return head + "</head><body>" + _safeSource + "</body></html>";
        }
        return head + "<style>html,body,iframe{border:0;margin:0;width:100%;height:100%;display:block;background:white}</style></head><body><iframe title=\"HTML file preview\" sandbox=\"allow-scripts allow-downloads\" allow=\"camera 'none'; microphone 'none'; geolocation 'none'; clipboard-read 'none'; clipboard-write 'none'\" referrerpolicy=\"no-referrer\" srcdoc=\"" + Escaped(Source) + "\"></iframe></body></html>";
    }

    /// <summary>The request filter (<c>contentRules</c>): <c>about:</c>,
    /// <c>data:</c> and <c>blob:</c> always; in Full mode also the reviewed
    /// origins; <paramref name="page"/> (the preview's own address) always.</summary>
    public bool Allows(string url, HtmlPreviewMode mode, string? page = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (mode == HtmlPreviewMode.Link)
        {
            return false;
        }
        if (url.StartsWith("about:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) || url.StartsWith("blob:", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }
        if (page is not null && url.Equals(page, StringComparison.Ordinal))
        {
            return true;
        }
        return mode == HtmlPreviewMode.Full && Origins.Any(origin => url.StartsWith(origin + "/", StringComparison.Ordinal) || url == origin);
    }

    private static string Escaped(string value) =>
        value.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    /// <summary>Bounds the review like the Mac: 2 s and 50,000 matches.</summary>
    private sealed class Scanner
    {
        private readonly DateTime _deadline = DateTime.UtcNow.AddSeconds(2);
        private int _remaining = 50_000;

        public List<Match> Matches(Regex expression, string text)
        {
            var result = new List<Match>();
            try
            {
                for (var match = expression.Match(text); match.Success; match = match.NextMatch())
                {
                    if (DateTime.UtcNow > _deadline || _remaining <= 0)
                    {
                        throw TooComplex();
                    }
                    result.Add(match);
                    _remaining--;
                }
            }
            catch (RegexMatchTimeoutException)
            {
                throw TooComplex();
            }
            return result;
        }

        public string? Attribute(string name, string text)
        {
            var expression = new Regex(@"\b" + name + @"\s*=\s*(?:""([^""]*)""|'([^']*)'|([^\s>]+))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
            var match = Matches(expression, text).FirstOrDefault();
            return match is null ? null : Enumerable.Range(1, 3).Where(group => match.Groups[group].Success).Select(group => match.Groups[group].Value).FirstOrDefault();
        }

        private static NoteOperationException TooComplex() =>
            new("This HTML document is too complex for preview analysis. Choose Only link or Open externally.");
    }

    private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    [GeneratedRegex(@"<script\b([^>]*)>", Options, 2000)]
    private static partial Regex ScriptTag();

    [GeneratedRegex(@"<(?:img|iframe|embed|source|video|audio|input|link|object)\b([^>]*)>", Options, 2000)]
    private static partial Regex ResourceTag();

    [GeneratedRegex(@"(?:url\(|@import\s+)(?:\s*[""']?)(https?://|//)([^\s""')]+)", Options, 2000)]
    private static partial Regex CssUrl();

    [GeneratedRegex(@"\b(?:fetch|EventSource|WebSocket)\s*\(\s*[""'](https?://|//)([^""']+)", Options, 2000)]
    private static partial Regex ScriptFetch();

    [GeneratedRegex(@"\bon[a-z]+\s*=|javascript\s*:", Options, 2000)]
    private static partial Regex InlineHandler();

    [GeneratedRegex(@"<meta\b(?=[^>]*\bhttp-equiv\s*=\s*(?:[""']?refresh[""']?))[^>]*>", Options, 2000)]
    private static partial Regex MetaRefresh();
}
