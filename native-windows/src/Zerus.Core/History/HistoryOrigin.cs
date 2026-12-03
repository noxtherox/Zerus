namespace Zerus.Core.History;

/// <summary>
/// This device's history <c>originId</c>, like the Apple apps'
/// <c>zerus.native.historyOriginId.v1</c> user default: a lowercase UUID
/// created once and kept in <c>%LOCALAPPDATA%\Zerus\WinUI\history-origin-id</c>.
/// </summary>
public static class HistoryOrigin
{
    private static readonly Lock Gate = new();
    private static string? _id;

    /// <summary>Overrides the storage location (tests, portable installs).</summary>
    public static string StoragePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Zerus", "WinUI", "history-origin-id");

    public static string Id
    {
        get
        {
            lock (Gate)
            {
                return _id ??= Load();
            }
        }
    }

    private static string Load()
    {
        try
        {
            if (File.Exists(StoragePath))
            {
                var stored = File.ReadAllText(StoragePath).Trim();
                if (Guid.TryParseExact(stored, "D", out var parsed))
                {
                    return parsed.ToString("D");
                }
            }
            var value = Guid.NewGuid().ToString("D");
            Directory.CreateDirectory(Path.GetDirectoryName(StoragePath)!);
            File.WriteAllText(StoragePath, value);
            return value;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Still a valid origin for this session; only grouping by device suffers.
            return Guid.NewGuid().ToString("D");
        }
    }
}
