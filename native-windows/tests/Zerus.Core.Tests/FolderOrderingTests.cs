namespace Zerus.Core.Tests;

/// <summary>Sidebar folder order, following native-macos MacFolderOrdering.swift
/// and MacWorkspace.reorderFolder/dropFolder.</summary>
public sealed class FolderOrderingTests
{
    private static readonly string[] Folders = ["b", "a", "a/y", "a/x", "c", "B"];

    [Fact]
    public void SortsSiblingsByPreferenceThenOrdinalNameWithChildrenUnderParents()
    {
        Assert.Equal(["B", "a", "a/x", "a/y", "b", "c"], new FolderOrdering(Folders, []).Ordered);
        Assert.Equal(["c", "a", "a/y", "a/x", "B", "b"], new FolderOrdering(Folders, ["c", "a/y", "a", "missing"]).Ordered);
        var ordering = new FolderOrdering(Folders, []);
        Assert.Equal((null, "a"), ordering.Neighbors("B"));
        Assert.Equal(("a/x", null), ordering.Neighbors("a/y"));
    }

    [Fact]
    public void MovesAFolderWithItsChildrenAmongSiblings()
    {
        var ordering = new FolderOrdering(Folders, []);
        var down = ordering.Reordered("a", "b", before: false);
        Assert.Equal(["B", "b", "a", "a/x", "a/y", "c"], down);
        Assert.Equal(["c", "B", "a", "a/x", "a/y", "b"], ordering.Reordered("c", "B", before: true));
        Assert.Null(ordering.Reordered("a/x", "b", before: true));
        Assert.Null(ordering.Reordered("a", "a", before: true));
        Assert.Null(ordering.Reordered("B", "a", before: true));
        // The stored order is applied on the next build.
        Assert.Equal(down, new FolderOrdering(Folders, down!).Ordered);
        Assert.Equal(["B", "a", "a/x", "a/y", "c", "b"], ordering.Dropped("b", "c"));
        Assert.Equal(["b", "B", "a", "a/x", "a/y", "c"], ordering.Dropped("b", "B"));
    }
}
