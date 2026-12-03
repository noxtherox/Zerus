namespace Zerus.Core.Editing;

/// <summary>A new fenced code block (MacCodeRequest.replacing without a
/// range, FencedCode.replacing(body:info:) of an empty block).</summary>
public static class CodeFence
{
    /// <summary>The fence is three backticks, or one longer than the longest
    /// run of them starting a code line; tildes when the language has a
    /// backtick. Line breaks are <c>\n</c> (the editor writes the note's own).</summary>
    public static string Markdown(string code, string language)
    {
        code = code.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        language = language.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal);
        var marker = language.Contains('`', StringComparison.Ordinal) ? '~' : '`';
        var longest = code.Split('\n').Select(line => line.Trim().TakeWhile(c => c == marker).Count()).DefaultIfEmpty(0).Max();
        var fence = new string(marker, Math.Max(3, longest + 1));
        return fence + language + "\n" + code + (code.Length == 0 ? string.Empty : "\n") + fence;
    }
}
