using System.Text;

namespace Zerus.Core.Tests;

/// <summary>In-place editing of <c>.zerus/type-icons.json</c>, following
/// native-macos MacFolderIconStorage.swift (<c>MacFolderIconDocument.setting</c>).</summary>
public sealed class FolderIconStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"zerus-icons-{Guid.CreateVersion7()}");

    public FolderIconStorageTests() => Directory.CreateDirectory(_root);

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Set(string? original, string folder, string? value)
    {
        var bytes = new FolderIconSnapshot(original is null ? null : Encoding.UTF8.GetBytes(original)).Setting(folder, value);
        return bytes is null ? "<null>" : Encoding.UTF8.GetString(bytes);
    }

    [Fact]
    public void CreatesTheFileWithAJsonEncoderMember()
    {
        Assert.Equal("{\"Work\\/Projects\": \"tabler:Briefcase\"}", Set(null, "Work/Projects", "tabler:Briefcase"));
        Assert.Equal("<null>", Set(null, "Work", null));
    }

    [Fact]
    public void AppendsAfterTheLastMemberWithTheFileLineEnding()
    {
        Assert.Equal("{\n  \"A\": \"tabler:Home\",\n  \"B\": \"😀\"\n}\n", Set("{\n  \"A\": \"tabler:Home\"\n}\n", "B", "😀"));
        Assert.Equal("{\r\n  \"A\": 1,\r\n  \"B\": \"tabler:Book\"\r\n}", Set("{\r\n  \"A\": 1\r\n}", "B", "tabler:Book"));
        Assert.Equal("{\"x\": \"tabler:Home\"}", Set("{}", "x", "tabler:Home"));
    }

    [Fact]
    public void ReplacesOnlyTheValueAndKeepsOtherBytes()
    {
        const string original = "{ \"B\" :\"tabler:Home\" , \"A\":{\"nested\":[1,\"}\"]} }";
        Assert.Equal("{ \"B\" :\"tabler:Book\" , \"A\":{\"nested\":[1,\"}\"]} }", Set(original, "B", "tabler:Book"));
        Assert.Equal(original, Set(original, "B", "tabler:Home"));
    }

    [Fact]
    public void RemovesAMemberAndItsSeparator()
    {
        const string original = "{\n  \"A\": \"tabler:Home\",\n  \"B\": \"tabler:Book\",\n  \"C\": \"😀\"\n}";
        Assert.Equal("{\n  \"B\": \"tabler:Book\",\n  \"C\": \"😀\"\n}", Set(original, "A", null));
        Assert.Equal("{\n  \"A\": \"tabler:Home\",\n  \"C\": \"😀\"\n}", Set(original, "B", null));
        Assert.Equal("{\n  \"A\": \"tabler:Home\",\n  \"B\": \"tabler:Book\"\n}", Set(original, "C", null));
        Assert.Equal("{\n  \n}", Set("{\n  \"A\": \"tabler:Home\"\n}", "A", null));
    }

    [Fact]
    public void RefusesDuplicatesNonStringValuesAndInvalidJson()
    {
        Assert.Throws<NoteOperationException>(() => Set("{\"A\":\"x\",\"A\":\"y\"}", "A", "tabler:Home"));
        Assert.Throws<NoteOperationException>(() => Set("{\"A\":1}", "A", "tabler:Home"));
        Assert.Throws<NoteOperationException>(() => Set("[]", "A", "tabler:Home"));
        Assert.Throws<NoteOperationException>(() => Set("{", "A", "tabler:Home"));
        Assert.Equal("tabler:Home", new FolderIconSnapshot("{\"A\\u0042\":\"tabler:Home\"}"u8.ToArray()).Icon("AB"));
    }

    [Fact]
    public void ValidatesValuesAndWritesThroughTheJournal()
    {
        Assert.True(FolderIconSnapshot.IsValidValue("tabler:BrandGithub"));
        Assert.True(FolderIconSnapshot.IsValidValue("👩‍💻"));
        Assert.False(FolderIconSnapshot.IsValidValue("tabler:1x"));
        Assert.False(FolderIconSnapshot.IsValidValue("ab"));
        Assert.False(FolderIconSnapshot.IsValidValue("😀😀"));

        Directory.CreateDirectory(Path.Combine(_root, "Work"));
        FolderIconSnapshot.Set(_root, FolderIconSnapshot.Read(_root), "Work", "tabler:Briefcase");
        var file = Path.Combine(_root, ".zerus", "type-icons.json");
        Assert.Equal("{\"Work\": \"tabler:Briefcase\"}", File.ReadAllText(file));
        var stale = FolderIconSnapshot.Read(_root);
        FolderIconSnapshot.Set(_root, FolderIconSnapshot.Read(_root), "Work", null);
        Assert.Equal("{}", File.ReadAllText(file));
        Assert.ThrowsAny<Exception>(() => FolderIconSnapshot.Set(_root, stale, "Work", "😀"));
        Assert.Throws<NoteOperationException>(() => FolderIconSnapshot.Set(_root, FolderIconSnapshot.Read(_root), "Missing", "😀"));
        Assert.Throws<NoteOperationException>(() => FolderIconSnapshot.Set(_root, FolderIconSnapshot.Read(_root), "Work", "no"));
    }
}
