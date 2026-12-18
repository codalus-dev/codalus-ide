using System.Collections;
using System.Collections.Specialized;

namespace Codalus.Shell.Controls;

/// <summary>
/// A row a <see cref="TableHeader"/> can sort: its value in a column, by the column's <see cref="TableColumn.SortKey"/>
/// (null: none, and such rows go last).
/// </summary>
public interface ISortableRow
{
    object? SortValue(string key);
}

/// <summary>
/// A view model's rows as a <see cref="TableHeader"/> shows them, sorted by a column (<see cref="TableSort"/>): the
/// same rows, in their order whenever the source changes. Rows that aren't <see cref="ISortableRow"/> keep their place
/// relative to each other, after the rows that are.
/// </summary>
public sealed class SortedItems : IList, IReadOnlyList<object?>, INotifyCollectionChanged, IDisposable
{
    private readonly IEnumerable _source;
    private readonly string _key;
    private readonly bool _descending;
    private List<object?> _items = [];

    public SortedItems(IEnumerable source, string key, bool descending)
    {
        _source = source;
        _key = key;
        _descending = descending;
        Sort();
        if (source is INotifyCollectionChanged changes)
        {
            changes.CollectionChanged += OnSourceChanged;
        }
    }

    public event NotifyCollectionChangedEventHandler? CollectionChanged;

    public IEnumerable Source => _source;

    public int Count => _items.Count;

    public object? this[int index]
    {
        get => _items[index];
        set => throw new NotSupportedException();
    }

    public bool IsFixedSize => false;

    public bool IsReadOnly => true;

    public bool IsSynchronized => false;

    public object SyncRoot => this;

    public void Dispose()
    {
        if (_source is INotifyCollectionChanged changes)
        {
            changes.CollectionChanged -= OnSourceChanged;
        }
    }

    private void OnSourceChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        Sort();
        CollectionChanged?.Invoke(this, new NotifyCollectionChangedEventArgs(NotifyCollectionChangedAction.Reset));
    }

    private void Sort() =>
        _items = [.. TableSort.Apply(_source.Cast<object?>(), _key, _descending, (row, key) => row is ISortableRow sortable ? sortable.SortValue(key) : null)];

    public IEnumerator<object?> GetEnumerator() => _items.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();

    public bool Contains(object? value) => _items.Contains(value);

    public int IndexOf(object? value) => _items.IndexOf(value);

    public void CopyTo(Array array, int index) => ((ICollection)_items).CopyTo(array, index);

    public int Add(object? value) => throw new NotSupportedException();

    public void Clear() => throw new NotSupportedException();

    public void Insert(int index, object? value) => throw new NotSupportedException();

    public void Remove(object? value) => throw new NotSupportedException();

    public void RemoveAt(int index) => throw new NotSupportedException();
}
