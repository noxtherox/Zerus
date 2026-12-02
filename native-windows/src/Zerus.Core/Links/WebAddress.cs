using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Zerus.Core.Links;

/// <summary>
/// Port of the macOS <c>MacWebAddress</c> (native-macos/Sources/MacWebAddress.swift),
/// which the production Mac app uses for saved-link identity: trim, drop one
/// pair of angle brackets, add <c>https://</c> when there is no scheme, then
/// parse and serialize with the WHATWG URL Standard (the <c>WebURL</c>
/// package). Only <c>http</c>/<c>https</c> addresses with a host are valid.
/// <para>
/// The WHATWG parser is reimplemented for everything an ASCII web address can
/// contain: userinfo, dotted and numeric IPv4 hosts, ports, dot segments,
/// backslashes and the path/query/fragment percent-encode sets. Inputs whose
/// result could differ between URL Standard revisions or needs IDNA
/// (non-ASCII or <c>xn--</c> hosts, IPv6 literals, percent-encoded hosts,
/// <c>^</c> in a path) throw <see cref="NoteOperationException"/> instead of
/// being guessed.
/// </para>
/// </summary>
public static partial class WebAddress
{
    private const string Unsupported = "This web address uses characters Zerus on Windows can’t check like the Mac yet. Use Zerus on Mac or iPhone to save it for now.";

    /// <summary><c>MacWebAddress.canonical</c>: the browser serialization, or
    /// null when the text is not an http(s) address with a host.</summary>
    public static string? Canonical(string raw) => Parse(raw)?.Serialized;

    /// <summary>The host of <see cref="Canonical"/>.</summary>
    public static string? Host(string raw) => Parse(raw)?.Host;

    /// <summary>Like <see cref="Canonical"/> but returns null instead of
    /// throwing for addresses this port cannot check.</summary>
    internal static string? TryCanonical(string raw)
    {
        try
        {
            return Canonical(raw);
        }
        catch (NoteOperationException)
        {
            return null;
        }
    }

    private sealed record Parsed(string Serialized, string Host);

    // Swift CharacterSet in MacWebAddress.
    private static bool IsTrimmed(char c) => (int)c is 0x09 or 0x0A or 0x0B or 0x0C or 0x0D or 0x20 or 0xA0 or 0x1680
        or (>= 0x2000 and <= 0x200A) or 0x2028 or 0x2029 or 0x202F or 0x205F or 0x3000 or 0xFEFF;

    private static Parsed? Parse(string raw)
    {
        var start = 0;
        var end = raw.Length;
        while (start < end && IsTrimmed(raw[start])) start++;
        while (end > start && IsTrimmed(raw[end - 1])) end--;
        var value = raw[start..end];
        if (value.StartsWith('<')) value = value[1..];
        if (value.EndsWith('>')) value = value[..^1];
        if (value.Length == 0)
        {
            return null;
        }
        if (!SchemePattern().IsMatch(value))
        {
            value = "https://" + value;
        }
        // URL parser: strip leading/trailing C0 control or space, then remove
        // every ASCII tab or newline.
        var first = 0;
        var last = value.Length;
        while (first < last && value[first] <= ' ') first++;
        while (last > first && value[last - 1] <= ' ') last--;
        var input = value[first..last].Replace("\t", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal).Replace("\r", string.Empty, StringComparison.Ordinal);
        var colon = input.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !SchemePattern().IsMatch(input))
        {
            return null;
        }
        var scheme = input[..colon].ToLowerInvariant();
        if (scheme is not ("http" or "https"))
        {
            return null;
        }
        var position = colon + 1;
        while (position < input.Length && input[position] is '/' or '\\') position++;
        var authorityEnd = position;
        while (authorityEnd < input.Length && input[authorityEnd] is not ('/' or '\\' or '?' or '#')) authorityEnd++;
        var authority = input[position..authorityEnd];
        var rest = input[authorityEnd..];

        // Authority: everything before the last '@' is userinfo.
        var at = authority.LastIndexOf('@');
        string username = string.Empty, password = string.Empty;
        if (at >= 0)
        {
            var userinfo = authority[..at];
            authority = authority[(at + 1)..];
            var split = userinfo.IndexOf(':', StringComparison.Ordinal);
            username = Encode(split < 0 ? userinfo : userinfo[..split], Userinfo);
            password = split < 0 ? string.Empty : Encode(userinfo[(split + 1)..], Userinfo);
        }
        if (authority.StartsWith('['))
        {
            throw new NoteOperationException(Unsupported);
        }
        var portSeparator = authority.IndexOf(':', StringComparison.Ordinal);
        var hostText = portSeparator < 0 ? authority : authority[..portSeparator];
        var portText = portSeparator < 0 ? string.Empty : authority[(portSeparator + 1)..];
        if (hostText.Length == 0)
        {
            return null;
        }
        var host = ParseHost(hostText);
        if (host is null)
        {
            return null;
        }
        int? port = null;
        if (portText.Length > 0)
        {
            if (!portText.All(char.IsAsciiDigit))
            {
                return null;
            }
            var digits = portText.TrimStart('0');
            if (digits.Length > 5 || (digits.Length > 0 && int.Parse(digits, CultureInfo.InvariantCulture) > 65535))
            {
                return null;
            }
            var number = digits.Length == 0 ? 0 : int.Parse(digits, CultureInfo.InvariantCulture);
            if (number != (scheme == "https" ? 443 : 80))
            {
                port = number;
            }
        }

        // Path, query, fragment.
        var hash = rest.IndexOf('#', StringComparison.Ordinal);
        var fragment = hash < 0 ? null : rest[(hash + 1)..];
        var beforeFragment = hash < 0 ? rest : rest[..hash];
        var question = beforeFragment.IndexOf('?', StringComparison.Ordinal);
        var query = question < 0 ? null : beforeFragment[(question + 1)..];
        var pathText = question < 0 ? beforeFragment : beforeFragment[..question];
        var segments = new List<string>();
        if (pathText.Length == 0)
        {
            segments.Add(string.Empty);
        }
        else
        {
            var parts = pathText.Split('/', '\\');
            // parts[0] is the empty text before the leading slash.
            for (var index = 1; index < parts.Length; index++)
            {
                var buffer = parts[index];
                var final = index == parts.Length - 1;
                if (IsDoubleDot(buffer))
                {
                    if (segments.Count > 0) segments.RemoveAt(segments.Count - 1);
                    if (final) segments.Add(string.Empty);
                }
                else if (IsSingleDot(buffer))
                {
                    if (final) segments.Add(string.Empty);
                }
                else
                {
                    if (buffer.Contains('^', StringComparison.Ordinal))
                    {
                        throw new NoteOperationException(Unsupported);
                    }
                    segments.Add(Encode(buffer, PathSet));
                }
            }
        }

        var output = new StringBuilder(scheme).Append("://");
        if (username.Length > 0 || password.Length > 0)
        {
            output.Append(username);
            if (password.Length > 0) output.Append(':').Append(password);
            output.Append('@');
        }
        output.Append(host);
        if (port is { } kept) output.Append(':').Append(kept.ToString(CultureInfo.InvariantCulture));
        foreach (var segment in segments) output.Append('/').Append(segment);
        if (query is not null) output.Append('?').Append(Encode(query, SpecialQuery));
        if (fragment is not null) output.Append('#').Append(Encode(fragment, FragmentSet));
        return new Parsed(output.ToString(), host);
    }

    private static bool IsSingleDot(string value) => value == "." || value.Equals("%2e", StringComparison.OrdinalIgnoreCase);

    private static bool IsDoubleDot(string value) =>
        value is ".." || value.Equals(".%2e", StringComparison.OrdinalIgnoreCase) || value.Equals("%2e.", StringComparison.OrdinalIgnoreCase) || value.Equals("%2e%2e", StringComparison.OrdinalIgnoreCase);

    /// <summary>The host parser for special URLs restricted to ASCII text:
    /// domains are lowercased, numeric hosts go through the IPv4 parser.</summary>
    private static string? ParseHost(string text)
    {
        if (text.Contains('%', StringComparison.Ordinal) || text.Any(c => c > '\u007F'))
        {
            // Percent-decoding and IDNA (UTS #46) are not reproduced.
            throw new NoteOperationException(Unsupported);
        }
        var domain = text.ToLowerInvariant();
        if (domain.Split('.').Any(label => label.StartsWith("xn--", StringComparison.Ordinal)))
        {
            throw new NoteOperationException(Unsupported);
        }
        if (domain.Any(c => c < ' ' || c is ' ' or '#' or '/' or ':' or '<' or '>' or '?' or '@' or '[' or '\\' or ']' or '^' or '|' or '%' or '\u007F'))
        {
            return null;
        }
        if (domain.Length == 0)
        {
            return null;
        }
        return EndsInNumber(domain) ? IPv4(domain) : domain;
    }

    private static bool EndsInNumber(string domain)
    {
        var parts = domain.Split('.').ToList();
        if (parts[^1].Length == 0)
        {
            if (parts.Count == 1) return false;
            parts.RemoveAt(parts.Count - 1);
        }
        var last = parts[^1];
        if (last.Length > 0 && last.All(char.IsAsciiDigit)) return true;
        return Number(last) is not null;
    }

    /// <summary>The URL Standard IPv4 parser (decimal, octal and hex parts).</summary>
    private static string? IPv4(string domain)
    {
        var parts = domain.Split('.').ToList();
        if (parts[^1].Length == 0 && parts.Count > 1) parts.RemoveAt(parts.Count - 1);
        if (parts.Count > 4) return null;
        var numbers = new List<ulong>();
        foreach (var part in parts)
        {
            if (Number(part) is not { } number) return null;
            numbers.Add(number);
        }
        for (var index = 0; index < numbers.Count - 1; index++)
        {
            if (numbers[index] > 255) return null;
        }
        if (numbers[^1] >= Math.Pow(256, 5 - numbers.Count)) return null;
        var address = numbers[^1];
        for (var index = 0; index < numbers.Count - 1; index++)
        {
            address += numbers[index] << (8 * (3 - index));
        }
        return string.Join('.', Enumerable.Range(0, 4).Select(index => ((address >> (8 * (3 - index))) & 0xFF).ToString(CultureInfo.InvariantCulture)));
    }

    private static ulong? Number(string text)
    {
        if (text.Length == 0) return null;
        var radix = 10;
        if (text.Length >= 2 && text[0] == '0' && text[1] is 'x' or 'X')
        {
            radix = 16;
            text = text[2..];
        }
        else if (text.Length >= 2 && text[0] == '0')
        {
            radix = 8;
            text = text[1..];
        }
        if (text.Length == 0) return 0;
        ulong value = 0;
        foreach (var c in text)
        {
            int digit = c switch
            {
                >= '0' and <= '9' => c - '0',
                >= 'a' and <= 'f' => c - 'a' + 10,
                >= 'A' and <= 'F' => c - 'A' + 10,
                _ => 99,
            };
            if (digit >= radix) return null;
            value = value * (ulong)radix + (ulong)digit;
            if (value > uint.MaxValue * 256UL) return value; // already too large; the caller refuses it
        }
        return value;
    }

    // Percent-encode sets (URL Standard).
    private static bool C0(int b) => b < 0x20 || b > 0x7E;
    private static bool FragmentSet(int b) => C0(b) || b is ' ' or '"' or '<' or '>' or '`';
    private static bool QuerySet(int b) => C0(b) || b is ' ' or '"' or '#' or '<' or '>';
    private static bool SpecialQuery(int b) => QuerySet(b) || b == '\'';
    private static bool PathSet(int b) => QuerySet(b) || b is '?' or '`' or '{' or '}';
    private static bool Userinfo(int b) => PathSet(b) || b is '/' or ':' or ';' or '=' or '@' or (>= '[' and <= '^') or '|';

    private static string Encode(string text, Func<int, bool> set)
    {
        byte[] bytes;
        try
        {
            bytes = new UTF8Encoding(false, true).GetBytes(text);
        }
        catch (EncoderFallbackException)
        {
            throw new NoteOperationException(Unsupported);
        }
        var output = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            if (set(b)) output.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            else output.Append((char)b);
        }
        return output.ToString();
    }

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9+.-]*:")]
    private static partial Regex SchemePattern();
}
