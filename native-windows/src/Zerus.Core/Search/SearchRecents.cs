namespace Zerus.Core.Search;

/// <summary>
/// Recently opened results (<c>MacSearchModel.visited</c> / <c>clearRecent</c>):
/// item ids, most recent first, at most <see cref="Capacity"/>. Pass
/// <see cref="Items"/> to <see cref="SearchEngine.Search"/>; the caller
/// persists them per vault (macOS keys them by the vault root).
/// </summary>
public sealed class SearchRecents
{
    public const int Capacity = 50;

    private readonly List<string> _items;

    public SearchRecents(IEnumerable<string>? saved = null) =>
        _items = saved is null ? [] : [.. saved.Take(Capacity)];

    public IReadOnlyList<string> Items => _items;

    /// <summary>Moves <paramref name="id"/> to the front.</summary>
    public void Visited(string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        _items.RemoveAll(item => item == id);
        _items.Insert(0, id);
        if (_items.Count > Capacity) _items.RemoveRange(Capacity, _items.Count - Capacity);
    }

    public void Clear() => _items.Clear();
}
