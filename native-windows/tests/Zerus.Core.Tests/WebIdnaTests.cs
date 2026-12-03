using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Zerus.Core.Links;

namespace Zerus.Core.Tests;

/// <summary>
/// Conformance of the WebURL IDNA port and the web-address host parser
/// against the vectors WebURL 0.4.2 itself passes (TestData/WebUrl, copied
/// from swift-url Sources/WebURLTestSupport/TestFilesData; see NOTICE.md).
/// </summary>
public sealed class WebIdnaTests
{
    private static string DataFile(string name, [CallerFilePath] string source = "") =>
        Path.Combine(Path.GetDirectoryName(source)!, "TestData", "WebUrl", name);

    // Tests/IDNATests/UTS46ConformanceTests.swift: cases where WebURL (with
    // UseSTD3ASCIIRules=false) produces the expected string although the
    // file, written for UseSTD3ASCIIRules=true, expects a P1/V6 error.
    private static readonly HashSet<int> Std3Tests = Std3();

    private static HashSet<int> Std3()
    {
        var set = new HashSet<int> { 425, 461, 1756, 1817, 1818, 1819, 1920, 2216, 2356, 2529, 2852, 2853, 2854, 3550, 3678, 4002, 4003, 4006, 4007, 4011, 4012, 4578, 4990, 5226, 5227, 5228, 6120, 6122, 6125, 6126, 6128, 6130, 6133, 6135, 6220, 6224 };
        foreach (var (first, last) in new[] { (1890, 1899), (3029, 3047), (3082, 3086), (3283, 3300), (4774, 4778), (5325, 5342) })
        {
            for (var index = first; index <= last; index++) set.Add(index);
        }
        return set;
    }

    // UTS46Conformance+WebURLIDNAReportHarness.swift.
    private static readonly HashSet<string> NonApplicableToAsciiN = ["A4_1", "A4_2", "V2", "V3", "NV8", "X3", "X4_2"];

    [Fact]
    public void ToAsciiMatchesWebUrlOnEveryUts46ConformanceVector()
    {
        var lines = File.ReadAllText(DataFile("IdnaTestV2.txt"), new UTF8Encoding(false, true)).Split('\n');
        var index = 0;
        var failures = new List<string>();
        foreach (var line in lines)
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }
            var pieces = line.Split(';');
            Assert.Equal(7, pieces.Length);
            var source = pieces[0].Trim(' ');
            var toUnicode = pieces[1].Trim(' ');
            if (toUnicode.Length == 0) toUnicode = source;
            var toUnicodeStatus = pieces[2].Trim(' ');
            if (toUnicodeStatus.Length == 0) toUnicodeStatus = "[]";
            var expected = pieces[3].Trim(' ');
            if (expected.Length == 0) expected = toUnicode;
            var status = pieces[4].Trim(' ');
            if (status.Length == 0) status = toUnicodeStatus;
            var steps = status.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var expectFailure = steps.Any(step => !NonApplicableToAsciiN.Contains(step));
            if (Std3Tests.Contains(index))
            {
                expectFailure = false;
            }
            var actual = WebIdna.ToAscii(Encoding.UTF8.GetBytes(source));
            var passed = expectFailure ? actual is null : actual == expected;
            if (!passed)
            {
                failures.Add($"#{index} {source} -> {actual ?? "(failure)"}; expected {(expectFailure ? "failure" : expected)}");
            }
            index++;
        }
        Assert.Equal(6235, index);
        Assert.Empty(failures);
    }

    [Fact]
    public void HostsMatchEveryWptToAsciiVector()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(DataFile("toascii.json")));
        var count = 0;
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind == JsonValueKind.String)
            {
                continue;
            }
            var input = entry.GetProperty("input").GetString()!;
            var output = entry.GetProperty("output");
            var url = "https://" + input + "/z";
            if (output.ValueKind == JsonValueKind.Null)
            {
                Assert.Null(WebAddress.Canonical(url));
            }
            else
            {
                var host = output.GetString()!;
                Assert.Equal(host, WebAddress.Host(url));
                Assert.Equal($"https://{host}/z", WebAddress.Canonical(url));
            }
            count++;
        }
        Assert.Equal(39, count);
    }

    /// <summary>Every absolute http(s) case of the WPT URL parser vectors
    /// that the Mac wrapper passes to WebURL unchanged.</summary>
    [Fact]
    public void AbsoluteHttpAddressesMatchTheWptParserVectors()
    {
        using var document = JsonDocument.Parse(File.ReadAllText(DataFile("urltestdata.json")));
        var failures = new List<string>();
        var count = 0;
        foreach (var entry in document.RootElement.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            var input = entry.GetProperty("input").GetString()!;
            if (!input.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !input.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            // MacWebAddress trims Unicode white space and one pair of angle
            // brackets before WebURL sees the text.
            var last = input[^1];
            if (char.IsWhiteSpace(last) || last is '>' or '﻿' or '​')
            {
                continue;
            }
            string? expected = entry.TryGetProperty("failure", out _) ? null : entry.GetProperty("href").GetString();
            string? actual;
            try
            {
                actual = WebAddress.Canonical(input);
            }
            catch (NoteOperationException)
            {
                actual = "(refused)";
            }
            if (actual != expected)
            {
                failures.Add($"{input} -> {actual ?? "(invalid)"}; expected {expected ?? "(invalid)"}");
            }
            count++;
        }
        Assert.True(count > 100, $"only {count} vectors ran");
        Assert.Empty(failures);
    }

    [Theory]
    [InlineData("https://bücher.example/", "https://xn--bcher-kva.example/")]
    [InlineData("https://BÜCHER.example/", "https://xn--bcher-kva.example/")]
    [InlineData("https://xn--bcher-kva.example/", "https://xn--bcher-kva.example/")]
    [InlineData("https://XN--BCHER-KVA.example/", "https://xn--bcher-kva.example/")]
    [InlineData("https://%C3%BC.example/", "https://xn--tda.example/")]
    [InlineData("münchen.de/straße?ü#ö", "https://xn--mnchen-3ya.de/stra%C3%9Fe?%C3%BC#%C3%B6")]
    [InlineData("https://faß.de/", "https://xn--fa-hia.de/")]
    [InlineData("https://ＥＸＡＭＰＬＥ.com/", "https://example.com/")]
    [InlineData("https://日本語。ＪＰ/", "https://xn--wgv71a119e.jp/")]
    [InlineData("https://xn--abc-/", "https://abc/")]
    [InlineData("https://０Ｘｃ０．０２５０．０１/", "https://192.168.0.1/")]
    [InlineData("https://é≮.example/", "https://xn--9ca672o.example/")]
    [InlineData("https://xn--zca.example/", "https://xn--zca.example/")]
    [InlineData("https://ex.com/a^b", "https://ex.com/a^b")]
    [InlineData("https://ex.com/^?^#^", "https://ex.com/^?^#^")]
    public void InternationalHostsAndCaretsFollowWebUrl(string raw, string canonical) =>
        Assert.Equal(canonical, WebAddress.Canonical(raw));

    [Theory]
    // NFC would compose '<' + U+0338, but WebURL refuses the '<' first
    // because it comes before any non-ASCII byte.
    [InlineData("https://≮é.example/")]
    [InlineData("https://ex／ample.com/")]
    [InlineData("https://xn--a.example/")]
    [InlineData("https://a‍b.example/")]
    [InlineData("https://́a.example/")]
    [InlineData("https://%FF.example/")]
    [InlineData("https://�.example/")]
    [InlineData("https://­/")]
    public void InvalidInternationalHostsAreRejected(string raw) => Assert.Null(WebAddress.Canonical(raw));

    [Fact]
    public void TextTheMacCannotReceiveIsRefused() =>
        Assert.Throws<NoteOperationException>(() => WebAddress.Canonical("https://a\uD800.example/"));
}
