using System.Text.Json;
using System.Text.Json.Serialization;

namespace Setledge;

internal sealed class ShelfItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? Text { get; set; }
    public string[] Paths { get; set; } = [];
    public byte[]? Png { get; set; }
    public string? Name { get; set; }
    public string Tags { get; set; } = "";
    public string Group { get; set; } = "";
    public bool Pinned { get; set; }
    public DateTime AddedAt { get; set; } = DateTime.Now;

    [JsonIgnore] public string Title => !string.IsNullOrWhiteSpace(Name) ? Name
        : Paths.Length > 0 ? FileTitle(Paths[0])
        : Png is not null ? "Image"
        : FirstLine(Text);

    private static string FirstLine(string? text)
    {
        var line = text.AsSpan().TrimStart();
        if (line.IsEmpty) return "Text";
        var end = line.IndexOfAny('\r', '\n');
        if (end < 0 && line.Length == text!.Length) return text;
        return (end < 0 ? line : line[..end]).ToString();
    }

    [JsonIgnore] public string Detail => string.Join("  ·  ", new[]
    {
        Paths.Length > 1 ? $"{Paths.Length} files" :
        Paths.Length == 1 ? (Path.GetExtension(Paths[0]) is { Length: > 1 } ext ? ext[1..].ToUpperInvariant() : "File or folder") :
        Png is not null ? "Image" : "Text",
        Group, Tags
    }.Where(value => !string.IsNullOrWhiteSpace(value)));

    private static string FileTitle(string path)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
        return string.IsNullOrEmpty(name) ? path : name;
    }
}

internal sealed partial class ShelfSettings
{
    public string DockEdge { get; set; } = "Right";
    public string Theme { get; set; } = "Default";
    public string Behavior { get; set; } = "SnapOnDragStart";
    public string DefaultDragEffect { get; set; } = "Copy";
    public int EdgeOffset { get; set; } = -1;
    public bool GroupMultipleFiles { get; set; } = true;
    public bool ShowTrayIcon { get; set; } = true;
    public bool RunAtLogin { get; set; }
    public string FontFamily { get; set; } = "Segoe UI";
    public int FontSize { get; set; } = 11;
}

internal sealed partial class ShelfStore : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _file;
    private readonly TimeSpan _retention;
    private HashSet<string>? _pinnedPaths;
    private HashSet<string>? _temporaryPaths;
    private bool _batchingPins;
    private bool _pinsChanged;
    private readonly Dictionary<Guid, DateTime> _expiry = [];
    private readonly System.Windows.Forms.Timer _timer = new();
    private List<(int Index, ShelfItem Item, DateTime Expires)> _undo = [];

    internal List<ShelfItem> Items { get; }
    internal ShelfSettings Settings { get; }
    internal event Action? Changed;
    internal event Action<string>? SaveFailed;

    internal ShelfStore(string root, string? legacyRoot, TimeSpan? retention = null)
    {
        _retention = retention ?? TimeSpan.FromMinutes(2);
        _file = Path.Combine(root, "shelf.json");
        _collectionsFile = Path.Combine(root, "collections.json");
        var state = Read<State>(_file, out var recovered);
        if (state is not null && state.Version != 1)
            throw new InvalidDataException("This data was created by a newer version of Setledge.");

        Settings = state?.Settings ?? (legacyRoot is null ? null : Read<ShelfSettings>(Path.Combine(legacyRoot, "settings.json"))) ?? new();
        Settings.FontSize = Math.Clamp(Settings.FontSize, 8, 28);
        Items = state?.Pinned ?? ImportShortcuts(legacyRoot);
        _collections = LoadCollections();
        _timer.Tick += (_, _) => Expire();
        PreserveInvalidFile(_file, recovered);
        if (state is null)
        {
            // Side-by-side migration never enables the new Run entry automatically.
            Settings.RunAtLogin = false;
            Write();
        }
    }

    private static List<ShelfItem> ImportShortcuts(string? root)
    {
        if (root is null) return [];
        var old = Read<Legacy>(Path.Combine(root, "shortcuts.json"));
        if (old is null || old.SchemaVersion != 1) return [];
        return old.Items.OrderBy(entry => entry.SortOrder)
            .Where(entry => !string.IsNullOrWhiteSpace(entry.TargetPath))
            .Select(entry => new ShelfItem
            {
                Id = entry.Id, Name = entry.DisplayName, Paths = [entry.TargetPath, ..(entry.AdditionalPaths ?? [])],
                AddedAt = entry.AddedAt, Pinned = true
            }).ToList();
    }

    internal void Add(ShelfItem item, bool pinned)
    {
        if (item.Paths.Length > 0)
        {
            var known = pinned
                ? _pinnedPaths ??= IndexPaths(true)
                : _temporaryPaths ??= IndexPaths(false);
            item.Paths = NormalizePaths(item.Paths).Where(known.Add).ToArray();
            if (item.Paths.Length == 0) return;
            if (!pinned && !Settings.GroupMultipleFiles && item.Paths.Length > 1)
            {
                Items.AddRange(item.Paths.Select(path => new ShelfItem { Paths = [path] }));
                Changed?.Invoke();
                return;
            }
        }
        if (item.Png is null && item.Paths.Length == 0 &&
            (string.IsNullOrWhiteSpace(item.Text) || Items.Any(existing => existing.Pinned == pinned && existing.Text == item.Text)))
            return;
        item.Pinned = pinned;
        if (pinned)
        {
            Items.Insert(Items.FindLastIndex(entry => entry.Pinned) + 1, item);
            NotifyPinChange();
            return;
        }
        Items.Add(item);
        Changed?.Invoke();
    }

    private static IEnumerable<string> NormalizePaths(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) continue;
            string full;
            try { full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { continue; }
            yield return full;
        }
    }
    private HashSet<string> IndexPaths(bool pinned) => Items.Where(item => item.Pinned == pinned)
        .SelectMany(item => item.Paths).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void ResetPathIndex() => _pinnedPaths = _temporaryPaths = null;

    internal void SetPinned(ShelfItem item, bool value)
    {
        if (item.Pinned == value) return;
        if (value && item.Paths.Length > 0)
        {
            Add(new ShelfItem { Paths = item.Paths, Name = item.Name, Group = item.Group, Tags = item.Tags }, true);
            return;
        }
        item.Pinned = value;
        ResetPathIndex();
        _expiry.Remove(item.Id);
        NotifyPinChange();
    }

    internal void SetPinned(IReadOnlyList<ShelfItem> items, bool value)
    {
        _batchingPins = true;
        try
        {
            foreach (var item in items) SetPinned(item, value);
        }
        finally
        {
            _batchingPins = false;
            if (_pinsChanged)
            {
                _pinsChanged = false;
                NotifyPinChange();
            }
        }
    }

    private void NotifyPinChange()
    {
        if (_batchingPins)
        {
            _pinsChanged = true;
            return;
        }
        Save();
        Schedule();
        Changed?.Invoke();
    }
    internal void Split(ShelfItem item)
    {
        var index = Items.IndexOf(item);
        if (index < 0 || item.Paths.Length < 2) return;
        Items.RemoveAt(index);
        Items.InsertRange(index, item.Paths.Select(path => new ShelfItem
        {
            Paths = [path], Pinned = item.Pinned, Tags = item.Tags, Group = item.Group, AddedAt = item.AddedAt
        }));
        if (item.Pinned) Save();
        Changed?.Invoke();
    }

    internal void Move(ShelfItem item, int delta)
    {
        var current = Items.IndexOf(item);
        if (current < 0 || delta == 0) return;
        for (var next = current + Math.Sign(delta); next >= 0 && next < Items.Count; next += Math.Sign(delta))
        {
            if (Items[next].Pinned != item.Pinned) continue;
            Items.RemoveAt(current);
            Items.Insert(next, item);
            if (item.Pinned) Save();
            Changed?.Invoke();
            return;
        }
    }

    internal void Remove(IReadOnlyList<ShelfItem> items)
    {
        var selected = items.ToHashSet();
        var deleted = Items.Select((item, index) => (Index: index, Item: item, Expires: _expiry.GetValueOrDefault(item.Id)))
            .Where(entry => selected.Contains(entry.Item)).ToList();
        if (deleted.Count == 0) return;
        _undo = deleted;
        Items.RemoveAll(selected.Contains);
        ResetPathIndex();
        foreach (var entry in deleted) _expiry.Remove(entry.Item.Id);
        if (deleted.Any(entry => entry.Item.Pinned)) Save();
        Schedule();
        Changed?.Invoke();
    }

    internal bool Undo()
    {
        if (_undo.Count == 0) return false;
        foreach (var entry in _undo)
        {
            Items.Insert(Math.Min(entry.Index, Items.Count), entry.Item);
            if (entry.Expires > DateTime.UtcNow) _expiry[entry.Item.Id] = entry.Expires;
        }
        if (_undo.Any(entry => entry.Item.Pinned)) Save();
        _undo.Clear();
        ResetPathIndex();
        Schedule();
        Changed?.Invoke();
        return true;
    }

    internal void Touch(IReadOnlyList<ShelfItem> items)
    {
        var deadline = DateTime.UtcNow + _retention;
        // A native drag pumps messages. Some rows may have expired before it returns.
        var live = items.Count > 8 ? Items.ToHashSet() : null;
        foreach (var item in items)
            if (!item.Pinned && (live?.Contains(item) ?? Items.Contains(item))) _expiry[item.Id] = deadline;
        Schedule();
    }

    private void Expire()
    {
        var now = DateTime.UtcNow;
        var expired = _expiry.Where(entry => entry.Value <= now).Select(entry => entry.Key).ToHashSet();
        foreach (var id in expired) _expiry.Remove(id);
        if (Items.RemoveAll(item => !item.Pinned && expired.Contains(item.Id)) > 0)
        {
            _temporaryPaths = null;
            Changed?.Invoke();
        }
        Schedule();
    }

    private void Schedule()
    {
        _timer.Stop();
        if (_expiry.Count == 0) return;
        _timer.Interval = (int)Math.Clamp((_expiry.Values.Min() - DateTime.UtcNow).TotalMilliseconds, 1, int.MaxValue);
        _timer.Start();
    }

    internal bool Save() => TrySave(Write);

    private bool TrySave(Action write)
    {
        try { write(); return true; }
        catch (IOException) { SaveFailed?.Invoke("Could not save changes. Check the data folder and retry."); }
        catch (UnauthorizedAccessException) { SaveFailed?.Invoke("Could not save changes. Check the data folder permissions."); }
        return false;
    }

    private void Write() => WriteAtomic(_file, new State(1, Settings, Items.Where(item => item.Pinned).ToList()));

    private static void WriteAtomic<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, value, Json);
                stream.Flush(flushToDisk: true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else File.Move(temporary, path);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private static void PreserveInvalidFile(string path, bool recovered)
    {
        if (recovered && File.Exists(path))
            File.Move(path, path + ".corrupt-" + Guid.NewGuid().ToString("N"));
    }

    private static T? Read<T>(string path) where T : class => Read<T>(path, out _);

    private static T? Read<T>(string path, out bool recovered) where T : class
    {
        recovered = false;
        Exception? failure = null;
        foreach (var candidate in new[] { path, path + ".bak" })
        {
            if (!File.Exists(candidate)) continue;
            try
            {
                using var stream = File.OpenRead(candidate);
                var result = JsonSerializer.Deserialize<T>(stream, Json) ?? throw new JsonException("Empty data.");
                recovered = candidate != path;
                return result;
            }
            catch (Exception error) when (error is JsonException or IOException) { failure = error; }
        }
        return failure is null ? null : throw new InvalidDataException($"Unable to read {Path.GetFileName(path)} and its backup.", failure);
    }

    public void Dispose() => _timer.Dispose();

    private sealed record State(int Version, ShelfSettings Settings, List<ShelfItem> Pinned);
    private sealed record Legacy(int SchemaVersion, List<LegacyItem> Items);
    private sealed record LegacyItem(Guid Id, string TargetPath, List<string> AdditionalPaths, string DisplayName, int SortOrder, DateTime AddedAt);
}
