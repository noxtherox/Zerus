using System.Text.RegularExpressions;

namespace Zerus.Core.Editing;

/// <summary>A highlighted token kind; Text is a string literal.</summary>
public enum CodeToken
{
    Comment,
    Text,
    Keyword,
    Number,
    Extra,
}

/// <summary>
/// Lexical syntax colouring for fenced code (port of MacCodeHighlight):
/// presentation only, never changes the source. Unknown languages get no
/// colours. Colours are the Mac's light/dark pairs.
/// </summary>
public static class CodeHighlight
{
    /// <summary>(light, dark) RGB per token, from MacCodeHighlight.</summary>
    public static (uint Light, uint Dark) Colour(CodeToken token) => token switch
    {
        CodeToken.Comment => (0x62686e, 0xa2a8ae),
        CodeToken.Text => (0x237943, 0x8bd49b),
        CodeToken.Keyword => (0x8b23ad, 0xd59bf6),
        CodeToken.Number => (0x9c5000, 0xf2b46d),
        _ => (0x006db0, 0x85c6ef),
    };

    private sealed record Grammar(string Comments, string Strings, string Words, string Extra, bool Insensitive);

    private const string DefaultStrings = @"""(?:\\[\s\S]|[^""\\])*""|'(?:\\[\s\S]|[^'\\])*'";
    private const string CComments = @"//[^\r\n]*|/\*[\s\S]*?(?:\*/|\z)";
    private const string Triples = @"""""""[\s\S]*?(?:""""""|\z)|'''[\s\S]*?(?:'''|\z)|`(?:\\[\s\S]|[^`\\])*(?:`|\z)|""(?:\\[\s\S]|[^""\\\r\n])*(?:""|(?=\r?\n)|\z)|'(?:\\[\s\S]|[^'\\\r\n])*(?:'|(?=\r?\n)|\z)";
    private const string Never = "(?!)";

    private static Grammar? For(string language) => language.ToLowerInvariant() switch
    {
        "swift" => new(CComments, Triples, "actor any as associatedtype async await break case catch class continue default defer deinit do else enum extension fallthrough false fileprivate final for func guard if import in init inout internal is let mutating nil nonisolated open operator override private protocol public repeat required rethrows return self Self some static struct subscript super switch throws throw true try typealias var weak where while", @"\b[A-Z][\w]*\b|@[A-Za-z_]\w*", false),
        "js" or "javascript" or "jsx" or "ts" or "typescript" or "tsx" => new(CComments, Triples, "abstract as async await boolean break case catch class const constructor continue debugger declare default delete do else enum export extends false finally for from function get if implements import in instanceof interface let namespace never new null number of private protected public readonly return set static string super switch symbol this throw true try type typeof undefined unknown var void while with yield", @"\b[A-Z][\w]*\b", false),
        "java" => new(CComments, Triples, "abstract assert boolean break byte case catch char class const continue default do double else enum extends false final finally float for if implements import instanceof int interface long native new null package private protected public return short static strictfp super switch synchronized this throw throws transient true try void volatile while", @"\b[A-Z][\w]*\b|@[A-Za-z_]\w*", false),
        "rust" or "rs" => new(CComments, Triples, "as async await break const continue crate dyn else enum extern false fn for if impl in let loop match mod move mut pub ref return self Self static struct super trait true type unsafe use where while", @"\b[A-Z][\w]*\b|\b\w+!", false),
        "python" or "py" => new(@"[#][^\r\n]*", Triples, "and as assert async await break class continue def del elif else except False finally for from global if import in is lambda None nonlocal not or pass raise return True try while with yield", @"@[A-Za-z_]\w*", false),
        "bash" or "sh" or "shell" or "zsh" => new(@"[#][^\r\n]*", Triples, "if then else elif fi case esac for select while until do done in function time export local readonly return exit source", @"\$\{[^}]*\}|\$[A-Za-z_]\w*", false),
        "json" => new(Never, @"""(?:\\[\s\S]|[^""\\])*(?:""|\z)", "true false null", Never, false),
        "yaml" or "yml" => new(@"[#][^\r\n]*", DefaultStrings, "true false null yes no on off", @"(?m)^[ \t-]*[A-Za-z_][\w.-]*(?=\s*:)", true),
        "sql" => new(@"--[^\r\n]*|/\*[\s\S]*?(?:\*/|\z)", DefaultStrings, "select from where insert into values update set delete create alter drop table index view join inner left right outer full on as and or not null is in exists between like order by group having limit offset union all distinct asc desc case when then else end primary key references default true false begin commit rollback", Never, true),
        "css" => new(@"/\*[\s\S]*?(?:\*/|\z)", DefaultStrings, "important inherit initial unset revert", @"[A-Za-z-]+(?=\s*:)|[.#][A-Za-z_][\w-]*", false),
        "html" or "xml" => new(@"<!--[\s\S]*?(?:-->|\z)", DefaultStrings, string.Empty, @"</?[A-Za-z][\w:.-]*|/?>|[A-Za-z_:][\w:.-]*(?=\s*=)", false),
        "markdown" or "md" => new(@"<!--[\s\S]*?(?:-->|\z)", @"`[^`\r\n]+`", string.Empty, @"(?m)^#{1,6}[ \t]+[^\r\n]*|\[[^\]\r\n]*\]\([^\)\r\n]*\)", false),
        _ => null,
    };

    private static readonly Dictionary<string, Regex?> Cache = new(StringComparer.Ordinal);

    /// <summary>Coloured ranges in <paramref name="code"/> for a fence language.</summary>
    public static List<(int Start, int Length, CodeToken Token)> Tokens(string code, string language)
    {
        var result = new List<(int, int, CodeToken)>();
        if (code.Length > 100_000 || Expression(language.Trim()) is not { } expression)
        {
            return result;
        }
        foreach (Match match in expression.Matches(code))
        {
            foreach (var (name, token) in new[] { ("comment", CodeToken.Comment), ("string", CodeToken.Text), ("keyword", CodeToken.Keyword), ("number", CodeToken.Number), ("extra", CodeToken.Extra) })
            {
                var group = match.Groups[name];
                if (group.Success)
                {
                    result.Add((group.Index, group.Length, token));
                    break;
                }
            }
        }
        return result;
    }

    private static Regex? Expression(string language)
    {
        var key = language.ToLowerInvariant();
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var cached)) return cached;
            Regex? expression = null;
            if (For(key) is { } grammar)
            {
                var words = string.Join('|', grammar.Words.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
                var keyword = words.Length == 0 ? Never : @"\b(?:" + words + @")\b";
                var pattern = "(?<comment>" + grammar.Comments + ")|(?<string>" + grammar.Strings + ")|(?<keyword>" + keyword + @")|(?<number>\b(?:0[xX][0-9a-fA-F]+|[0-9]+(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)\b)|(?<extra>" + grammar.Extra + ")";
                expression = new Regex(pattern, RegexOptions.CultureInvariant | (grammar.Insensitive ? RegexOptions.IgnoreCase : RegexOptions.None), TimeSpan.FromMilliseconds(200));
            }
            Cache[key] = expression;
            return expression;
        }
    }

    /// <summary>The info string's first word of an opening fence (```lang).</summary>
    public static string FenceLanguage(string prefix)
    {
        var line = prefix.TrimStart(' ', '\t', '>');
        var fence = line.TakeWhile(c => c is '`' or '~').Count();
        return fence < 3 ? string.Empty : line[fence..].Trim().Split([' ', '\t', '\r', '\n', '{'], 2)[0];
    }
}
