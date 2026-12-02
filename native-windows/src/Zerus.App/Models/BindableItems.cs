using System.Collections;

namespace Zerus.App.Models;

/// <summary>
/// Read-only list for <c>ItemsControl.ItemsSource</c> that works under Native AOT.
/// </summary>
/// <remarks>
/// With dynamic code disabled, C#/WinRT can only marshal a .NET collection to
/// XAML when its generator has emitted interface tables for it, and it does so
/// only for non-generic partial classes declared in this project (not for
/// <c>List&lt;T&gt;</c> or <c>ObservableCollection&lt;T&gt;</c> boxed to
/// <c>object</c>). Lists are replaced wholesale, so change notification is not
/// needed.
/// </remarks>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1010", Justification = "Non-generic on purpose: generic interfaces would need extra WinRT interop tables under AOT.")]
public sealed partial class BindableItems(IEnumerable<object> items) : IList
{
    private readonly object[] _items = items.ToArray();

    public int Count => _items.Length;
    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => _items;

    public object? this[int index]
    {
        get => _items[index];
        set => throw new NotSupportedException();
    }

    public bool Contains(object? value) => Array.IndexOf(_items, value) >= 0;
    public int IndexOf(object? value) => Array.IndexOf(_items, value);
    public void CopyTo(Array array, int index) => _items.CopyTo(array, index);
    public IEnumerator GetEnumerator() => _items.GetEnumerator();

    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
