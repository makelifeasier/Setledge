namespace Setledge;

internal sealed record ShelfCollection(Guid Id, string Name, bool Pinned, List<ShelfItem> Items)
{
    internal bool ContainsMember(ShelfItem item) => Items.Any(other => other.Id == item.Id ||
        item.Paths.Length > 0 && other.Paths.Intersect(item.Paths, StringComparer.OrdinalIgnoreCase).Any());
}

internal sealed partial class ShelfStore
{
    private readonly string _collectionsFile;
    private readonly List<ShelfCollection> _collections;

    internal IReadOnlyList<ShelfCollection> Collections => _collections;
    internal event Action? CollectionsChanged;

    private List<ShelfCollection> LoadCollections()
    {
        var state = Read<CollectionState>(_collectionsFile, out var recovered);
        if (state is not null && state.Version != 1)
            throw new InvalidDataException("These collections were created by a newer version of Setledge.");
        PreserveInvalidFile(_collectionsFile, recovered);
        return state?.Groups ?? [];
    }

    internal ShelfCollection? CreateCollection(string name)
    {
        name = name.Trim();
        if (!ValidCollectionName(name, Guid.Empty)) return null;
        var collection = new ShelfCollection(Guid.NewGuid(), name, false, []);
        _collections.Add(collection);
        CollectionsChanged?.Invoke();
        return collection;
    }

    internal bool RenameCollection(Guid id, string name)
    {
        name = name.Trim();
        return ValidCollectionName(name, id) && UpdateCollection(id, collection => collection with { Name = name });
    }

    internal bool SetCollectionPinned(Guid id, bool pinned) =>
        UpdateCollection(id, collection => collection with { Pinned = pinned });

    internal bool RemoveCollection(Guid id) => UpdateCollection(id, _ => null);

    internal int AddToCollection(Guid id, IEnumerable<ShelfItem> items)
    {
        var added = 0;
        var saved = UpdateCollection(id, collection =>
        {
            var paths = collection.Items.SelectMany(item => item.Paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var copies = new List<ShelfItem>();
            foreach (var item in items)
            {
                if (item.Paths.Length > 0)
                {
                    foreach (var path in NormalizePaths(item.Paths).Where(paths.Add))
                        copies.Add(CopyMember(item, path));
                }
                else if (item.Png is { Length: > 0 } || item.Text is { Length: > 0 })
                {
                    copies.Add(CopyMember(item, null));
                }
            }
            added = copies.Count;
            return added == 0 ? collection : collection with { Items = [.. collection.Items, .. copies] };
        });
        return saved ? added : 0;
    }

    internal bool UpdateCollectionItem(Guid groupId, ShelfItem edited) =>
        UpdateCollection(groupId, collection =>
        {
            var index = collection.Items.FindIndex(item => item.Id == edited.Id);
            if (index < 0) return collection;
            var items = new List<ShelfItem>(collection.Items);
            items[index] = edited;
            return collection with { Items = items };
        });
    internal bool RemoveCollectionItem(Guid groupId, Guid itemId) =>
        UpdateCollection(groupId, collection => collection with
        {
            Items = collection.Items.Where(item => item.Id != itemId).ToList()
        });

    internal bool RestoreCollectionItem(Guid groupId, ShelfItem item, int index) =>
        UpdateCollection(groupId, collection =>
        {
            // A file may have been dropped again while the undo action was visible.
            if (collection.ContainsMember(item)) return collection;
            var restored = new List<ShelfItem>(collection.Items);
            restored.Insert(Math.Clamp(index, 0, restored.Count), item);
            return collection with { Items = restored };
        });

    internal bool MoveCollectionItem(Guid groupId, Guid itemId, int direction)
    {
        if (direction == 0) return false;
        return UpdateCollection(groupId, collection =>
        {
            var items = collection.Items;
            int index = items.FindIndex(item => item.Id == itemId);
            int next = index + Math.Sign(direction);
            if (index < 0 || next < 0 || next >= items.Count) return collection;
            var reordered = new List<ShelfItem>(items);
            (reordered[index], reordered[next]) = (reordered[next], reordered[index]);
            return collection with { Items = reordered };
        });
    }

    private bool ValidCollectionName(string name, Guid id) => name.Length is > 0 and <= 80 &&
        !_collections.Any(group => group.Id != id && string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase));

    private bool UpdateCollection(Guid id, Func<ShelfCollection, ShelfCollection?> change)
    {
        int index = _collections.FindIndex(collection => collection.Id == id);
        if (index < 0) return false;
        var original = _collections[index];
        var updated = change(original);
        if (original == updated) return false;

        if (updated is null) _collections.RemoveAt(index);
        else _collections[index] = updated;

        bool saved = !original.Pinned && updated?.Pinned != true || TrySave(() =>
            WriteAtomic(_collectionsFile, new CollectionState(1, _collections.Where(group => group.Pinned).ToList())));
        if (!saved)
        {
            if (updated is null) _collections.Insert(index, original);
            else _collections[index] = original;
            return false;
        }

        CollectionsChanged?.Invoke();
        return true;
    }

    private static ShelfItem CopyMember(ShelfItem item, string? path) => new()
    {
        Name = item.Paths.Length < 2 ? item.Name : null,
        Paths = path is null ? [] : [path],
        Text = path is null && item.Png is null ? item.Text : null,
        Png = path is null ? item.Png : null,
        Tags = item.Tags,
        Group = item.Group
    };

    private sealed record CollectionState(int Version, List<ShelfCollection> Groups);
}
