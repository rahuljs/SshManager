using System.Collections;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;

namespace System.Windows.Data;

public interface ICollectionView : IEnumerable
{
    Predicate<object>? Filter { get; set; }
    Collection<PropertyGroupDescription> GroupDescriptions { get; }
    Collection<SortDescription> SortDescriptions { get; }
    void Refresh();
}

public interface ICollectionViewLiveShaping
{
    bool CanChangeLiveSorting { get; }
    bool? IsLiveGrouping { get; set; }
    bool? IsLiveSorting { get; set; }
    ObservableCollection<string> LiveGroupingProperties { get; }
    ObservableCollection<string> LiveSortingProperties { get; }
}

public sealed record PropertyGroupDescription(string PropertyName);

/// <summary>Heading row that a grouped list shows above each group.</summary>
public sealed record GroupHeader(string Name, int ItemCount);

public static class CollectionViewSource
{
    public static ICollectionView GetDefaultView(IEnumerable source) => new CollectionView(source);
}

/// <summary>
/// A sorted, filtered, optionally grouped view of a collection. Avalonia lists have no group headings of their own,
/// so <see cref="Rows"/> holds the headings and items in display order. Enumerating the view gives the items only.
/// </summary>
public sealed class CollectionView : ICollectionView, ICollectionViewLiveShaping
{
    private readonly IEnumerable _source;
    private readonly HashSet<INotifyPropertyChanged> _watched = new(ReferenceEqualityComparer.Instance);
    private List<object> _items = [];
    private bool _dirty = true, _queued;

    public CollectionView(IEnumerable source)
    {
        _source = source;
        if (source is INotifyCollectionChanged n) n.CollectionChanged += (_, _) => Invalidate();
    }

    public Predicate<object>? Filter { get; set; }
    public Collection<PropertyGroupDescription> GroupDescriptions { get; } = [];
    public Collection<SortDescription> SortDescriptions { get; } = [];
    public bool CanChangeLiveSorting => true;
    public bool? IsLiveGrouping { get; set; }
    public bool? IsLiveSorting { get; set; }
    public ObservableCollection<string> LiveGroupingProperties { get; } = [];
    public ObservableCollection<string> LiveSortingProperties { get; } = [];

    /// <summary>What the list on screen shows. Replaced as a whole when something changes.</summary>
    public IReadOnlyList<object> Rows { get; private set; } = [];
    public event EventHandler? RowsChanged;

    public IEnumerator GetEnumerator()
    {
        if (_dirty) _items = Build();
        return _items.GetEnumerator();
    }

    public void Refresh()
    {
        _items = Build();
        _dirty = false;
        var rows = new List<object>();
        if (GroupDescriptions.Count == 0) rows.AddRange(_items);
        else
            foreach (var group in _items.GroupBy(i => Get(i, GroupDescriptions[0].PropertyName)?.ToString() ?? ""))
            {
                rows.Add(new GroupHeader(group.Key, group.Count()));
                rows.AddRange(group);
            }
        if (rows.SequenceEqual(Rows)) return;
        Rows = rows;
        RowsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Many changes in a row (a reload) become one refresh.</summary>
    private void Invalidate()
    {
        _dirty = true;
        if (_queued) return;
        _queued = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() => { _queued = false; Refresh(); });
    }

    private List<object> Build()
    {
        var all = _source.Cast<object>().ToList();
        Watch(all);
        IEnumerable<object> items = Filter is null ? all : all.Where(o => Filter(o));
        IOrderedEnumerable<object>? ordered = null;
        foreach (var sort in SortDescriptions)
        {
            object? Key(object o) => Get(o, sort.PropertyName);
            var comparer = Comparer<object?>.Create((a, b) => a is string x && b is string y
                ? string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase) : Comparer.Default.Compare(a, b));
            ordered = (ordered, sort.Direction) switch
            {
                (null, ListSortDirection.Ascending) => items.OrderBy(Key, comparer),
                (null, _) => items.OrderByDescending(Key, comparer),
                (_, ListSortDirection.Ascending) => ordered.ThenBy(Key, comparer),
                _ => ordered.ThenByDescending(Key, comparer),
            };
        }
        return (ordered ?? items).ToList();
    }

    private void Watch(List<object> all)
    {
        if (LiveSortingProperties.Count + LiveGroupingProperties.Count == 0) return;
        var now = new HashSet<INotifyPropertyChanged>(all.OfType<INotifyPropertyChanged>(), ReferenceEqualityComparer.Instance);
        foreach (var gone in _watched.Where(w => !now.Contains(w)).ToList()) { gone.PropertyChanged -= OnItemChanged; _watched.Remove(gone); }
        foreach (var item in now) if (_watched.Add(item)) item.PropertyChanged += OnItemChanged;
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || LiveSortingProperties.Contains(e.PropertyName) || LiveGroupingProperties.Contains(e.PropertyName))
            Invalidate();
    }

    private static object? Get(object item, string property) => item.GetType().GetProperty(property)?.GetValue(item);
}
