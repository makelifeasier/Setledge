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
    private HashSet<string>? _paths;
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

    internal bool Add(ShelfItem item, bool pinned)
    {
        if (item.Paths.Length > 0)
        {
            if (pinned) return PinPaths(item);
            var known = _paths ??= Items.SelectMany(row => row.Paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
            item.Paths = NormalizePaths(item.Paths).Where(known.Add).ToArray();
            if (item.Paths.Length == 0) return false;
            if (!Settings.GroupMultipleFiles && item.Paths.Length > 1)
            {
                Items.AddRange(item.Paths.Select(path => new ShelfItem { Paths = [path] }));
                Changed?.Invoke();
                return true;
            }
        }
        else if (item.Png is null)
        {
            if (string.IsNullOrWhiteSpace(item.Text)) return false;
            var existing = Items.FirstOrDefault(row => row.Text == item.Text);
            if (existing is not null) return pinned && SetPinned(existing, true);
        }

        if (pinned) return InsertPinned(item);
        item.Pinned = false;
        Items.Add(item);
        Changed?.Invoke();
        return true;
    }

    private bool PinPaths(ShelfItem incoming)
    {
        var pinned = Items.Where(row => row.Pinned).SelectMany(row => row.Paths)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        incoming.Paths = NormalizePaths(incoming.Paths).Where(pinned.Add).ToArray();
        if (incoming.Paths.Length == 0) return false;
        var staged = Items.FirstOrDefault(row => !row.Pinned &&
            row.Paths.SequenceEqual(incoming.Paths, StringComparer.OrdinalIgnoreCase));
        if (staged is not null) return SetPinned(staged, true);
        return InsertPinned(incoming);
    }

    private bool InsertPinned(ShelfItem item)
    {
        item.Pinned = true;
        Items.Insert(Items.FindLastIndex(row => row.Pinned) + 1, item);
        if (!Save())
        {
            Items.Remove(item);
            item.Pinned = false;
            return false;
        }

        if (item.Paths.Length > 0)
        {
            RemoveTemporaryCopies(item.Paths.ToHashSet(StringComparer.OrdinalIgnoreCase));
            _paths = null;
            Schedule();
        }
        Changed?.Invoke();
        return true;
    }

    // A pin can cover just part of a staged batch. Only remove the paths it covers.
    private void RemoveTemporaryCopies(HashSet<string> files, HashSet<string>? text = null)
    {
        for (int i = Items.Count - 1; i >= 0 && !Items[i].Pinned; i--)
        {
            var other = Items[i];
            if (other.Paths.Length != 0)
            {
                if (!other.Paths.Any(files.Contains)) continue;
                other.Paths = other.Paths.Where(path => !files.Contains(path)).ToArray();
                if (other.Paths.Length != 0) continue;
            }
            else if (other.Text is null || text?.Contains(other.Text) != true) continue;
            _expiry.Remove(other.Id);
            Items.RemoveAt(i);
        }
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

    internal bool SetPinned(ShelfItem item, bool value) => SetPinned([item], value);

    internal bool SetPinned(IReadOnlyList<ShelfItem> items, bool value)
    {
        var affected = items.Where(item => item.Pinned != value).ToHashSet();
        if (affected.Count == 0) return false;
        var original = Items.ToArray();
        Items.RemoveAll(affected.Contains);
        if (Items.Count == original.Length) return false;
        // Keep each original object, including its id, tags, file order and preview.
        var moving = original.Where(affected.Contains).ToArray();
        foreach (var item in moving) item.Pinned = value;
        Items.InsertRange(Items.FindLastIndex(item => item.Pinned) + 1, moving);
        if (!Save())
        {
            foreach (var item in moving) item.Pinned = !value;
            Items.Clear();
            Items.AddRange(original);
            return false;
        }
        foreach (var item in moving) _expiry.Remove(item.Id);
        Schedule();
        Changed?.Invoke();
        return true;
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
        _paths = null;
        foreach (var entry in deleted) _expiry.Remove(entry.Item.Id);
        if (deleted.Any(entry => entry.Item.Pinned)) Save();
        Schedule();
        Changed?.Invoke();
    }

    internal bool Undo()
    {
        if (_undo.Count == 0) return false;
        // If something was dropped again after deletion, keep the pinned reference.
        var pins = _undo.Where(entry => entry.Item.Pinned).Select(entry => entry.Item).ToArray();
        if (pins.Length != 0)
            RemoveTemporaryCopies(pins.SelectMany(item => item.Paths).ToHashSet(StringComparer.OrdinalIgnoreCase),
                pins.Select(item => item.Text).OfType<string>().ToHashSet(StringComparer.Ordinal));

        var paths = Items.SelectMany(item => item.Paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var texts = Items.Select(item => item.Text).OfType<string>().ToHashSet(StringComparer.Ordinal);
        int boundary = Items.FindLastIndex(row => row.Pinned) + 1;
        foreach (var entry in _undo)
        {
            var item = entry.Item;
            if (item.Paths.Length > 0)
            {
                item.Paths = item.Paths.Where(paths.Add).ToArray();
                if (item.Paths.Length == 0) continue;
            }
            else if (item.Text is { } text && !texts.Add(text)) continue;
            int index = item.Pinned ? Math.Min(entry.Index, boundary) : Math.Clamp(entry.Index, boundary, Items.Count);
            Items.Insert(index, item);
            if (item.Pinned) boundary++;
            if (entry.Expires > DateTime.UtcNow) _expiry[item.Id] = entry.Expires;
        }
        if (pins.Length != 0) Save();
        _undo.Clear();
        _paths = null;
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
            _paths = null;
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
