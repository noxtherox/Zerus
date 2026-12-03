using System.Globalization;

namespace Zerus.Core;

/// <summary>What <see cref="PreferenceFile.Read{T}"/> found.</summary>
/// <param name="Value">The parsed preferences; null when the file is missing or unreadable.</param>
/// <param name="Issue">Why the file couldn't be used, for the user; null when it was fine or missing.</param>
/// <param name="BackupPath">The copy kept of an unreadable file, if one could be made.</param>
/// <param name="SaveBlocked">True when the unreadable file could not be copied:
/// saving now would destroy the only copy, so the caller must not write it.</param>
public sealed record PreferenceRead<T>(T? Value, string? Issue, string? BackupPath, bool SaveBlocked) where T : class;

/// <summary>
/// Reads a per-device preferences file without ever losing it: a file that
/// can't be read or parsed is copied to
/// <c>&lt;name&gt;.unreadable-&lt;yyyyMMdd-HHmmss&gt;</c> beside it before
/// defaults are used, and when no copy can be made the caller is told to
/// stop saving (macOS reads <c>UserDefaults</c>, which can't be corrupted
/// this way; the Windows app keeps a JSON file).
/// </summary>
public static class PreferenceFile
{
    public static PreferenceRead<T> Read<T>(string path, Func<string, T?> parse, DateTimeOffset now) where T : class
    {
        ArgumentNullException.ThrowIfNull(parse);
        if (!File.Exists(path))
        {
            return new(null, null, null, false);
        }
        string reason;
        try
        {
            var text = File.ReadAllText(path);
            try
            {
                if (parse(text) is { } value)
                {
                    return new(value, null, null, false);
                }
                reason = "it is empty or not a settings object";
            }
            catch (Exception error) when (error is System.Text.Json.JsonException or FormatException or NotSupportedException or InvalidOperationException)
            {
                reason = error.Message;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            reason = error.Message;
        }
        try
        {
            var backup = BackupPath(path, now);
            File.Copy(path, backup, overwrite: false);
            return new(null, $"Your settings file couldn't be read ({reason}). Default settings are in use; the unreadable file was kept as {backup}.", backup, false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return new(null, $"Your settings file couldn't be read ({reason}) and no copy of it could be made ({error.Message}). Default settings are in use and changes won't be saved until {path} can be read, moved or deleted.", null, true);
        }
    }

    /// <summary>A free <c>&lt;path&gt;.unreadable-&lt;timestamp&gt;[-n]</c> beside the file.</summary>
    public static string BackupPath(string path, DateTimeOffset now)
    {
        var stem = path + ".unreadable-" + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var candidate = stem;
        for (var index = 2; File.Exists(candidate) || Directory.Exists(candidate); index++)
        {
            candidate = stem + "-" + index.ToString(CultureInfo.InvariantCulture);
        }
        return candidate;
    }

    /// <summary>A stored choice, or the fallback when it isn't one of the
    /// options (macOS <c>MacNoteLayout</c>, <c>MacInterfaceZoom.validated</c>).</summary>
    public static int Choice(int value, IReadOnlyCollection<int> options, int fallback) =>
        options.Contains(value) ? value : fallback;

    /// <summary>A stored choice (ordinal), or the fallback (macOS
    /// <c>MacNumericDateFormat.validated</c>, <c>NativeNoteSort(rawValue:) ?? fallback</c>).</summary>
    public static string Choice(string? value, IReadOnlyCollection<string> options, string fallback) =>
        value is not null && options.Contains(value, StringComparer.Ordinal) ? value : fallback;

    /// <summary>The nearest option (macOS <c>MacTypography.nearest</c>);
    /// the fallback for NaN or infinity.</summary>
    public static double Nearest(double value, IReadOnlyList<double> options, double fallback)
    {
        if (!double.IsFinite(value) || options.Count == 0)
        {
            return fallback;
        }
        var best = options[0];
        foreach (var option in options)
        {
            if (Math.Abs(option - value) < Math.Abs(best - value))
            {
                best = option;
            }
        }
        return best;
    }
}
