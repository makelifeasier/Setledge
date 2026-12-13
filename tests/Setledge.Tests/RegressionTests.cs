using System.Drawing.Imaging;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Xunit;

namespace Setledge.Tests;

public sealed class RegressionTests
{
    [Fact]
    public void UnicodeMultilineRoundTripUsesTextOnly() => Sta(() =>
    {
        const string payload = "  第一行 🧪\r\nSecond line\t ";
        var data = Assert.IsType<DataObject>(OleTransfer.Write([new ShelfItem { Text = payload }]));
        Assert.True(data.GetDataPresent(DataFormats.UnicodeText, false));
        Assert.False(data.GetDataPresent(DataFormats.FileDrop, false));
        Assert.Equal(payload, OleTransfer.Read(data)?.Text);
    });

    [Fact]
    public void FileBatchesRoundTripUnicodePathsWithoutText() => Sta(() =>
    {
        string[] paths = [@"D:\测试\first.pdf", @"D:\测试\second.png", @"D:\folder"];
        var data = Assert.IsType<DataObject>(OleTransfer.Write([
            new ShelfItem { Paths = paths[..2] }, new ShelfItem { Paths = paths[2..] }
        ]));
        Assert.True(data.GetDataPresent(DataFormats.FileDrop, false));
        Assert.False(data.GetDataPresent(DataFormats.UnicodeText, false));
        Assert.Equal(paths, OleTransfer.Read(data)?.Paths);
        Assert.Null(OleTransfer.Write([new ShelfItem { Paths = [paths[0]] }, new ShelfItem { Text = "a" }]));
    });

    [Fact]
    public void ImageRoundTripPreservesPixelsAndHasNoPath() => Sta(() =>
    {
        using var sample = new Bitmap(8, 6);
        sample.SetPixel(3, 2, Color.FromArgb(127, 186, 34, 65));
        using var image = new MemoryStream();
        sample.Save(image, ImageFormat.Png);
        var data = Assert.IsType<DataObject>(OleTransfer.Write([new ShelfItem { Png = image.ToArray() }]));
        Assert.True(data.GetDataPresent("PNG", false));
        Assert.False(data.GetDataPresent(DataFormats.FileDrop, false));
        var read = Assert.IsType<ShelfItem>(OleTransfer.Read(data));
        Assert.NotNull(read.Png);
        using var stream = new MemoryStream(read.Png);
        using var bitmap = new Bitmap(stream);
        Assert.Equal(sample.GetPixel(3, 2), bitmap.GetPixel(3, 2));
    });

    [Fact]
    public void PinnedTextAndFontSurviveRestartWithTemporaryItemsExcluded() => WithStore((store, root) =>
    {
        var pinned = new ShelfItem { Text = "  多行\r\n Hello ", Tags = "work, draft", Group = "Reviews" };
        store.Add(pinned, false);
        store.SetPinned(pinned, true);
        store.Add(new ShelfItem { Text = "temporary" }, false);
        store.Settings.FontFamily = "Consolas";
        store.Settings.FontSize = 16;
        store.Save();
        using var restart = new ShelfStore(root, null);
        var restored = Assert.Single(restart.Items);
        Assert.True(restored.Pinned);
        Assert.Equal(pinned.Text, restored.Text);
        Assert.Equal(pinned.Tags, restored.Tags);
        Assert.Equal(pinned.Group, restored.Group);
        Assert.Equal("Consolas", restart.Settings.FontFamily);
        Assert.Equal(16, restart.Settings.FontSize);
    });

    [Fact]
    public void PinFilesCopiesReferenceAndDeleteUndoNeverTouchesOriginal() => WithStore((store, root) =>
    {
        var target = Path.Combine(root, "保留.txt");
        File.WriteAllText(target, "original");
        var item = new ShelfItem { Paths = [target] };
        store.Add(item, false);
        store.SetPinned(item, true);
        Assert.Equal(2, store.Items.Count);
        var pinned = Assert.Single(store.Items, entry => entry.Pinned);
        store.Remove([item, pinned]);
        Assert.Empty(store.Items);
        Assert.Equal("original", File.ReadAllText(target));
        Assert.True(store.Undo());
        Assert.Equal(2, store.Items.Count);
        Assert.False(store.Undo());
        using var restart = new ShelfStore(root, null);
        Assert.Equal(target, Assert.Single(Assert.Single(restart.Items).Paths));
    });

    [Fact]
    public void LegacyBackupMigratesWithoutRewritingSource() => WithStore((_, root) =>
    {
        var legacy = Path.Combine(root, "legacy");
        Directory.CreateDirectory(legacy);
        var id = Guid.NewGuid();
        var old = Path.Combine(legacy, "shortcuts.json.bak");
        var source = JsonSerializer.Serialize(new
        {
            schemaVersion = 1,
            items = new[] { new { id, targetPath = @"C:\first.txt", additionalPaths = new[] { @"C:\second.txt" },
                displayName = "Some files", sortOrder = 0, addedAt = DateTime.Now } }
        });
        File.WriteAllText(old, source);
        File.WriteAllText(Path.Combine(legacy, "shortcuts.json"), "truncated");
        using var migrated = new ShelfStore(Path.Combine(root, "upgrade"), legacy);
        var item = Assert.Single(migrated.Items);
        Assert.Equal(id, item.Id);
        Assert.Equal("Some files", item.Title);
        Assert.Equal(2, item.Paths.Length);
        Assert.Equal(source, File.ReadAllText(old));
        Assert.Equal("truncated", File.ReadAllText(Path.Combine(legacy, "shortcuts.json")));
    });

    [Fact]
    public void DeduplicationAndBatchSplitKeepFileIdentity() => WithStore((store, _) =>
    {
        store.Add(new ShelfItem { Paths = [@"C:\One.txt", @"C:\Two.txt", @"c:\one.txt"] }, false);
        var item = Assert.Single(store.Items);
        Assert.Equal(2, item.Paths.Length);
        store.Add(new ShelfItem { Paths = [@"C:\one.txt"] }, false);
        Assert.Single(store.Items);
        store.Split(item);
        Assert.Equal(2, store.Items.Count);
        Assert.All(store.Items, entry => Assert.Single(entry.Paths));
        store.Remove([store.Items[0]]);
        store.Add(new ShelfItem { Paths = [@"C:\One.txt"] }, false);
        Assert.Equal(2, store.Items.Count);
    });

    [Fact]
    public void OnlySuccessfullyTransferredTemporaryItemsExpire() => WithStore((_, root) =>
    {
        using var store = new ShelfStore(root, null, TimeSpan.FromMilliseconds(25));
        var canceled = new ShelfItem { Text = "canceled" };
        var copied = new ShelfItem { Text = "copied" };
        var pinned = new ShelfItem { Text = "pinned" };
        store.Add(canceled, false);
        store.Add(copied, false);
        store.Add(pinned, true);
        store.Touch([copied, pinned]);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (store.Items.Contains(copied) && clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Assert.DoesNotContain(copied, store.Items);
        Assert.Contains(canceled, store.Items);
        Assert.Contains(pinned, store.Items);
    });
    internal static void WithStore(Action<ShelfStore, string> action) => Sta(() =>
    {
        var root = Directory.CreateTempSubdirectory("DropShelf-tests-").FullName;
        try
        {
            using var store = new ShelfStore(root, null);
            action(store, root);
        }
        finally { Directory.Delete(root, true); }
    });

    private static void Sta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }
}
