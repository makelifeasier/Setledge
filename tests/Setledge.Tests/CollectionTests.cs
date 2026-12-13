using System.Drawing.Imaging;
using Xunit;
using static Setledge.Tests.RegressionTests;

namespace Setledge.Tests;

public sealed class CollectionTests
{
    [Fact]
    public void PinnedGroupSurvivesRestartWithEachNativePayloadAndSessionGroupIsExcluded() =>
        WithStore((store, root) =>
        {
            string a = Path.Combine(root, "first.bin");
            string b = Path.Combine(root, "second.bin");
            const string text = "原文 🍃\r\n第二行 ";
            using var bitmap = new Bitmap(4, 3);
            bitmap.SetPixel(2, 1, Color.DarkOrange);
            using var png = new MemoryStream();
            bitmap.Save(png, ImageFormat.Png);
            byte[] image = png.ToArray();

            var saved = Assert.IsType<ShelfCollection>(store.CreateCollection("Brief"));
            var temporary = Assert.IsType<ShelfCollection>(store.CreateCollection("Review later"));
            Assert.Equal(2, store.AddToCollection(saved.Id, [new ShelfItem { Paths = [a, b] }]));
            Assert.Equal(1, store.AddToCollection(saved.Id, [new ShelfItem { Text = text }]));
            Assert.Equal(1, store.AddToCollection(saved.Id, [new ShelfItem { Png = image }]));
            Assert.Equal(1, store.AddToCollection(temporary.Id, [new ShelfItem { Text = "temporary" }]));
            Assert.False(File.Exists(Path.Combine(root, "collections.json")));
            Assert.True(store.SetCollectionPinned(saved.Id, true));
            Assert.Empty(store.Items);

            using var restart = new ShelfStore(root, null);
            var reopened = Assert.Single(restart.Collections);
            Assert.True(reopened.Pinned);
            Assert.Equal("Brief", reopened.Name);
            Assert.Equal(4, reopened.Items.Count);
            Assert.Equal(new[] { a, b }, OleTransfer.Write(reopened.Items.Take(2).ToArray())!.GetFileDropList().Cast<string>());
            Assert.Equal(text, OleTransfer.Write([reopened.Items[2]])!.GetText(TextDataFormat.UnicodeText));
            var imagePayload = OleTransfer.Write([reopened.Items[3]])!;
            Assert.False(imagePayload.GetDataPresent(DataFormats.FileDrop, false));
            var received = OleTransfer.Read(imagePayload)!;
            using var restored = new Bitmap(new MemoryStream(received.Png!));
            Assert.Equal(bitmap.GetPixel(2, 1), restored.GetPixel(2, 1));
            Assert.Null(OleTransfer.Write(reopened.Items));
        });

    [Fact]
    public void ReorderingAndRemovalUseStableIdentityWithoutDeletingFiles() =>
        WithStore((store, root) =>
        {
            var group = Assert.IsType<ShelfCollection>(store.CreateCollection("Draft"));
            string path = Path.Combine(root, "original.txt");
            File.WriteAllText(path, "keep it");
            var shelfItem = new ShelfItem { Paths = [path] };
            store.Add(shelfItem, false);

            Assert.Equal(2, store.AddToCollection(group.Id, [shelfItem, new ShelfItem { Text = "note" }]));
            var copy = store.Collections[0].Items[0];
            Assert.NotEqual(shelfItem.Id, copy.Id);
            Assert.Equal(0, store.AddToCollection(group.Id, [shelfItem]));
            Assert.True(store.MoveCollectionItem(group.Id, copy.Id, +1));
            Assert.Equal(copy.Id, store.Collections[0].Items[1].Id);
            Assert.True(store.RenameCollection(group.Id, "Release"));
            Assert.Null(store.CreateCollection(" release "));
            Assert.True(store.SetCollectionPinned(group.Id, true));
            Assert.True(store.RemoveCollectionItem(group.Id, copy.Id));

            using var restart = new ShelfStore(root, null);
            var saved = Assert.Single(restart.Collections);
            Assert.Equal("Release", saved.Name);
            Assert.Equal("note", Assert.Single(saved.Items).Text);
            Assert.Equal("keep it", File.ReadAllText(path));
            Assert.Same(shelfItem, Assert.Single(store.Items));

            Assert.True(store.RemoveCollection(group.Id));
            using var afterDelete = new ShelfStore(root, null);
            Assert.Empty(afterDelete.Collections);
        });

    [Fact]
    public void FailedPinLeavesCollectionAndEntriesInSession() =>
        WithStore((store, root) =>
        {
            var group = Assert.IsType<ShelfCollection>(store.CreateCollection("Working notes"));
            Assert.Equal(1, store.AddToCollection(group.Id, [new ShelfItem { Text = "recoverable" }]));
            Directory.CreateDirectory(Path.Combine(root, "collections.json.tmp"));
            string? failure = null;
            store.SaveFailed += message => failure = message;

            Assert.False(store.SetCollectionPinned(group.Id, true));
            Assert.NotNull(failure);
            var unchanged = Assert.Single(store.Collections);
            Assert.False(unchanged.Pinned);
            Assert.Equal("recoverable", Assert.Single(unchanged.Items).Text);
        });

    [Fact]
    public void EditingAPinnedCollectionRowKeepsItsIdentityAndNativeText()
    {
        WithStore((store, root) =>
        {
            var group = Assert.IsType<ShelfCollection>(store.CreateCollection("Editable"));
            Assert.Equal(1, store.AddToCollection(group.Id, [new ShelfItem { Text = "original" }]));
            Assert.True(store.SetCollectionPinned(group.Id, true));
            var item = Assert.Single(Assert.Single(store.Collections).Items);
            Assert.False(store.UpdateCollectionItem(group.Id, new ShelfItem { Text = "unknown" }));

            const string text = "修改后的文字\r\n第二行";
            Assert.True(store.UpdateCollectionItem(group.Id, new ShelfItem { Id = item.Id, Text = text }));
            using var reopened = new ShelfStore(root, null);
            var saved = Assert.Single(Assert.Single(reopened.Collections).Items);
            Assert.Equal(item.Id, saved.Id);
            Assert.Equal(text, OleTransfer.Write([saved])!.GetText(TextDataFormat.UnicodeText));
        });
    }
}
