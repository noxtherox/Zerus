namespace Zerus.Core.Tests;

/// <summary>
/// Byte-exact checks of <see cref="AppleJson"/> against files the Mac app
/// wrote with <c>JSONSerialization</c> (<c>.prettyPrinted, .sortedKeys,
/// .withoutEscapingSlashes</c>) in a local Apple vault named by
/// <c>ZERUS_APPLE_VAULT</c>. Read-only; skipped when it is not set.
/// </summary>
public sealed class AppleJsonRealTests
{
    private static readonly string[] MacFiles = ["views.json", "saved-views.json", "properties-pane.json", "native-bulk-history.json"];

    [Fact]
    public void MacWrittenPrettyJsonRoundTripsExactly()
    {
        var vault = Environment.GetEnvironmentVariable("ZERUS_APPLE_VAULT");
        Assert.SkipWhen(string.IsNullOrEmpty(vault), "ZERUS_APPLE_VAULT is not set.");
        var files = MacFiles
            .Select(name => Path.Combine(vault!, ".zerus", name))
            .Where(File.Exists)
            .ToList();
        Assert.SkipWhen(files.Count == 0, "No local Apple vault.");
        var checkedFiles = 0;
        foreach (var file in files)
        {
            var bytes = File.ReadAllBytes(file);
            string written;
            try
            {
                written = AppleJson.Write(AppleJson.Parse(bytes), pretty: true, emptyContainers: true, fractions: false);
            }
            catch (AppleJsonUnsupportedException)
            {
                continue;
            }
            Assert.Equal(System.Text.Encoding.UTF8.GetString(bytes), written);
            checkedFiles++;
        }
        Assert.True(checkedFiles > 0, "Every Mac-written file was refused.");
    }
}
