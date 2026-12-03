namespace Zerus.Core.Tests;

/// <summary>Recent-vault edits and New Vault…, following
/// native-macos MacRecentVaults.swift and MacRecentVaultsTests.swift.</summary>
public sealed class RecentVaultListTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-recents-{Guid.CreateVersion7()}");

    public RecentVaultListTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void TouchMovesToTheFrontCaseInsensitivelyAndKeepsTheLimit()
    {
        List<string> recents = [@"C:\A", @"C:\B", @"C:\C"];
        RecentVaultList.Touch(recents, @"c:\b", limit: 3);
        Assert.Equal([@"c:\b", @"C:\A", @"C:\C"], recents);
        RecentVaultList.Touch(recents, @"C:\D", limit: 3);
        Assert.Equal([@"C:\D", @"c:\b", @"C:\A"], recents);
    }

    [Fact]
    public void ForgettingRemovesVaultAndItsIconOnly()
    {
        var path = Path.Combine(_root, "Vault");
        Directory.CreateDirectory(path);
        List<string> recents = [path, @"D:\Other\Vault"];
        var icons = new Dictionary<string, string>
        {
            [RecentVaultList.IconKey(path + Path.DirectorySeparatorChar)] = "image:abc.png",
            [RecentVaultList.IconKey(@"D:\Other\Vault")] = "emoji:🌿",
        };
        Assert.Equal("image:abc.png", RecentVaultList.Forget(recents, icons, path.ToLowerInvariant()));
        Assert.Equal([@"D:\Other\Vault"], recents);
        Assert.Equal([@"D:\OTHER\VAULT"], icons.Keys);
        Assert.True(Directory.Exists(path));
        Assert.Null(RecentVaultList.Forget(recents, icons, path));
    }

    [Fact]
    public void IconKeysMatchTheStoredFormat()
    {
        Assert.Equal(@"C:\USERS\ME\NOTES", RecentVaultList.IconKey(@"C:\Users\me\Notes\"));
        Assert.Equal(@"C:\USERS\ME\NOTES", RecentVaultList.IconKey(@"C:\Users\me\Notes"));
    }

    [Fact]
    public void CreateMakesOnlyAnEmptyFolder()
    {
        var path = RecentVaultList.Create(_root, "  Notes ");
        Assert.Equal(Path.Combine(_root, "Notes"), path);
        Assert.True(Directory.Exists(path));
        Assert.Empty(Directory.EnumerateFileSystemEntries(path));
    }

    [Fact]
    public void CreateNeverReusesAnExistingName()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Notes"));
        File.WriteAllText(Path.Combine(_root, "Taken"), "x");
        Assert.Throws<NoteOperationException>(() => RecentVaultList.Create(_root, "Notes"));
        Assert.Throws<NoteOperationException>(() => RecentVaultList.Create(_root, "taken"));
        Assert.Throws<NoteOperationException>(() => RecentVaultList.Create(Path.Combine(_root, "missing"), "Notes"));
        Assert.False(Directory.Exists(Path.Combine(_root, "missing")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData("..")]
    [InlineData(".")]
    [InlineData("C:")]
    [InlineData("What?")]
    [InlineData("Trailing.")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    public void InvalidNamesAreRefused(string name)
    {
        Assert.NotNull(RecentVaultList.NameIssue(name));
        Assert.Throws<NoteOperationException>(() => RecentVaultList.Create(_root, name));
        Assert.Empty(Directory.EnumerateFileSystemEntries(_root));
    }

    [Theory]
    [InlineData("Notes")]
    [InlineData("Work notes 2026")]
    [InlineData("Zettel · Café")]
    [InlineData(".hidden vault")]
    public void ValidNamesAreAccepted(string name) => Assert.Null(RecentVaultList.NameIssue(name));
}
