using Xunit;
using static Setledge.Tests.RegressionTests;

namespace Setledge.Tests;

public sealed class WorkspaceTests
{
    [Fact]
    public void BothViewsShareOneWindowAndKeepStateAfterResizing() => WithStore((store, _) =>
    {
        var saved = store.CreateCollection("Field notes")!;
        store.AddToCollection(saved.Id, [new ShelfItem { Text = "first\r\n  第二行" }]);
        store.CreateCollection("Second");
        store.Add(new ShelfItem { Text = "test text" }, false);
        using var form = Open(store);
        var handle = form.Handle;
        var original = form.Bounds;
        var list = Find<ListView>(form, "ShelfItems");
        list.Items[0].Selected = true;
        form.ShowCollections();
        var pane = Find<CollectionPane>(form, "CollectionPane");
        var picker = Find<ComboBox>(pane, "CollectionPicker");
        var rows = Find<ListView>(pane, "CollectionItems");
        Assert.Same(form, pane.FindForm());
        Assert.Empty(form.OwnedForms);
        Assert.Equal(original, form.Bounds);
        Assert.False(list.Visible);
        Assert.True(rows.Visible);
        Assert.Equal("first", rows.Items[0].Text);
        rows.Items[0].Selected = true;
        Assert.Equal("first\r\n  第二行", Find<TextBox>(pane, "CollectionPreview").Text);
        picker.SelectedIndex = 1;
        Assert.Empty(rows.Items.Cast<ListViewItem>());
        form.ShowShelf();
        Assert.Single(list.SelectedItems.Cast<ListViewItem>());
        Assert.False(pane.Visible);
        form.Width = ShelfPlacement.Pixels(820, form.DeviceDpi);
        Assert.True(list.Visible && pane.Visible);
        Assert.True(list.RectangleToScreen(list.ClientRectangle).Right < pane.RectangleToScreen(pane.ClientRectangle).Left);
        Assert.Equal(1, picker.SelectedIndex);
        Assert.True(pane.AddItems([new ShelfItem { Text = "second" }]));
        Assert.Equal("second", rows.Items[0].Text);
        form.Width = original.Width;
        Assert.NotEqual(list.Visible, pane.Visible);
        form.ShowCollections();
        Assert.Equal(handle, form.Handle);
        Assert.Same(pane, Find<CollectionPane>(form, "CollectionPane"));
        Assert.Equal("second", rows.Items[0].Text);
    });

    [Theory]
    [InlineData(8, "Light")]
    [InlineData(11, "Dark")]
    [InlineData(20, "Light")]
    public void MinimumSizeKeepsEachDropAreaAndActionReachable(int size, string theme) => WithStore((store, _) =>
    {
        store.Settings.FontSize = size;
        store.Settings.Theme = theme;
        store.Add(new ShelfItem { Text = "一行内容" }, true);
        store.Add(new ShelfItem { Text = "Another item" }, false);
        var group = store.CreateCollection(new string('w', 80))!;
        store.AddToCollection(group.Id, [new ShelfItem { Text = "Visible item" }]);
        using var form = Open(store);
        form.Size = form.MinimumSize;
        var shelf = Find<ListView>(form, "ShelfItems");
        Assert.Equal(2, shelf.Items.Count);
        Assert.True(((ShelfItem)shelf.Items[0].Tag!).Pinned);
        Assert.False(((ShelfItem)shelf.Items[1].Tag!).Pinned);
        shelf.Items[1].Selected = true;
        CheckFullRow(shelf);
        Assert.True(shelf.Items[1].Bounds.Bottom <= shelf.ClientSize.Height);
        CheckButtons(form);
        form.ShowCollections();
        CheckFullRow(Find<ListView>(form, "CollectionItems"));
        CheckButtons(form);

        static void CheckFullRow(ListView list)
        {
            Assert.True(list.Visible);
            var row = list.Items[0].Bounds;
            Assert.True(row.Height > 0 && row.Bottom <= list.ClientSize.Height,
                $"{list.Name}: row {row} does not fit {list.ClientSize}.");
        }

        static void CheckButtons(Control root)
        {
            foreach (Control child in root.Controls)
            {
                if (!child.Visible) continue;
                if (child is Button) Assert.True(root.ClientRectangle.Contains(child.Bounds),
                    $"{child.AccessibleName}: button {child.Bounds} outside {root.ClientRectangle}.");
                CheckButtons(child);
            }
        }
    });

    [Fact]
    public void CreatingAndRemovingLastGroupUpdatesExistingPane() => WithStore((store, _) =>
    {
        using var form = Open(store);
        form.ShowCollections();
        var picker = Find<ComboBox>(form, "CollectionPicker");
        Assert.False(picker.Visible);
        var group = store.CreateCollection("Research")!;
        Assert.True(picker.Visible);
        Assert.Equal("Research", picker.Text);
        Assert.True(store.RemoveCollection(group.Id));
        Assert.False(picker.Visible);
        form.ShowShelf();
        form.ShowCollections();
        Assert.Single(form.Controls.Find("CollectionPane", true));
    });

    [Fact]
    public void ClickingEachPageCopiesNativeUnicodeAndRemovingDoesNotCopy() => WithStore((store, _) =>
    {
        const string note = "  多行文字\r\nこんにちは  🌿  ";
        var item = new ShelfItem { Text = note };
        store.Add(item, false);
        var group = store.CreateCollection("Notes")!;
        store.AddToCollection(group.Id, [item]);
        var copies = new List<DataObject>();
        using var form = new ShelfWindow(store, copies.Add) { Opacity = 0, TopMost = false };
        form.Show();
        var shelf = Find<ListView>(form, "ShelfItems");
        RowClick(shelf, false);
        Assert.Equal(note, OleTransfer.Read(Assert.Single(copies))?.Text);
        Assert.False(copies[0].GetDataPresent(DataFormats.FileDrop));
        form.ShowCollections();
        var list = Find<ListView>(form, "CollectionItems");
        RowClick(list, false);
        Assert.Equal(2, copies.Count);
        Assert.Equal(note, OleTransfer.Read(copies[1])?.Text);
        RowClick(list, true);
        Assert.Empty(store.Collections.Single().Items);
        Assert.Single(store.Items);
        form.ShowShelf();
        RowClick(shelf, true);
        Assert.Empty(store.Items);
        Assert.Equal(2, copies.Count);
        Assert.True(store.Undo());
        Assert.Equal(note, store.Items.Single().Text);
    });

    [Fact]
    public void FirstDropCreatesOnlyOneSessionGroupAndKeepsTypedMembers() => WithStore((store, root) =>
    {
        using var form = Open(store);
        form.ShowCollections();
        var pane = Find<CollectionPane>(form, "CollectionPane");
        Assert.Empty(store.Collections);
        Assert.False(pane.AddItems([]));
        Assert.False(pane.AddItems([new ShelfItem()]));
        Assert.Empty(store.Collections);
        string[] names = [Path.Combine(root, "草稿.txt"), Path.Combine(root, " second.txt")];
        const string text = "  A\r\nB  ";
        Assert.True(pane.AddItems([new ShelfItem { Paths = names }, new ShelfItem { Text = text }]));
        Assert.True(pane.AddItems([new ShelfItem { Text = "another" }]));
        var session = Assert.Single(store.Collections);
        Assert.False(session.Pinned);
        Assert.Equal(4, session.Items.Count);
        Assert.Equal(names, session.Items.SelectMany(item => item.Paths).ToArray());
        Assert.Equal(text, session.Items[2].Text);
        using var reloaded = new ShelfStore(root, null);
        Assert.Empty(reloaded.Collections);
    });

    [Fact]
    public void UndoMemberHonorsTheActiveGroupOrderAndDiskState() => WithStore((store, root) =>
    {
        var group = store.CreateCollection("Project")!;
        store.CreateCollection("Other");
        string path = Path.Combine(root, "Draft.txt");
        store.AddToCollection(group.Id, [new ShelfItem { Paths = [path] }, new ShelfItem { Text = "second" }]);
        Assert.True(store.SetCollectionPinned(group.Id, true));
        using var form = Open(store);
        form.ShowCollections();
        var pane = Find<CollectionPane>(form, "CollectionPane");
        var list = Find<ListView>(pane, "CollectionItems");
        var picker = Find<ComboBox>(pane, "CollectionPicker");
        RowClick(list, true);
        Assert.Equal("second", Assert.Single(store.Collections[0].Items).Text);
        picker.SelectedIndex = 1;
        pane.UndoRemoval();
        Assert.Empty(store.Collections[1].Items);
        Assert.Single(store.Collections[0].Items);
        picker.SelectedIndex = 0;
        pane.UndoRemoval();
        using (var reloaded = new ShelfStore(root, null))
        {
            var members = Assert.Single(reloaded.Collections).Items;
            Assert.Equal(path, Assert.Single(members[0].Paths));
            Assert.Equal("second", members[1].Text);
        }
        RowClick(list, true);
        Assert.True(pane.AddItems([new ShelfItem { Paths = [path] }]));
        pane.UndoRemoval();
        Assert.Equal(2, store.Collections[0].Items.Count);
        Assert.Equal("second", store.Collections[0].Items[0].Text);
        Assert.Equal(path, Assert.Single(store.Collections[0].Items[1].Paths));
    });

    [Fact]
    public void OneListPinsOnReleaseAndCancelsWhenMovingToRemove() => WithStore((store, root) =>
    {
        var note = new ShelfItem { Text = "keep temporary" };
        var file = new ShelfItem { Paths = [Path.Combine(root, "原件.pdf")], Name = "Brief" };
        store.Add(note, false);
        store.Add(file, false);
        var copies = new List<DataObject>();
        using var form = new ShelfWindow(store, copies.Add) { Opacity = 0, TopMost = false };
        store.Changed += form.RefreshItems;
        form.Show();
        Application.DoEvents();
        var list = Find<ListView>(form, "ShelfItems");
        var original = list.Handle;
        list.Items[0].Selected = true;
        void Pin(int rowIndex, bool cancel = false)
        {
            var row = list.Items[rowIndex].Bounds;
            var y = (row.Top + row.Height / 2) << 16;
            int pin = (row.Right - ShelfPlacement.Pixels(47, list.DeviceDpi)) | y;
            int remove = (row.Right - ShelfPlacement.Pixels(16, list.DeviceDpi)) | y;
            Assert.True(PostMessage(list.Handle, 0x0201, 1, pin));
            Assert.True(PostMessage(list.Handle, 0x0202, 0, cancel ? remove : pin));
            Application.DoEvents();
        }
        Pin(1, cancel: true);
        Assert.False(file.Pinned);
        Assert.Equal(2, store.Items.Count);
        Pin(1);
        Assert.True(file.Pinned);
        Assert.Equal(2, list.Items.Count);
        Assert.Same(file, list.Items[0].Tag);
        Assert.Same(note, Assert.Single(list.SelectedItems.Cast<ListViewItem>()).Tag);
        using (var read = new ShelfStore(root, null)) Assert.Equal(file.Id, Assert.Single(read.Items).Id);
        Pin(0);
        Assert.False(file.Pinned);
        Assert.Empty(copies);
        Assert.Equal(original, list.Handle);
        using var after = new ShelfStore(root, null);
        Assert.Empty(after.Items);
        store.Changed -= form.RefreshItems;
    });

    [Fact]
    public void SingleListClearsOnlyTemporaryRowsAndUndoesTheirRemoval() => WithStore((store, _) =>
    {
        store.Add(new ShelfItem { Text = "saved" }, true);
        store.Add(new ShelfItem { Text = "session 1" }, false);
        store.Add(new ShelfItem { Text = "session 2" }, false);
        using var form = Open(store);
        store.Changed += form.RefreshItems;
        var list = Find<ListView>(form, "ShelfItems");
        form.ClearTemporary();
        Assert.Equal("saved", Assert.Single(list.Items.Cast<ListViewItem>()).Text);
        Assert.True(store.Undo());
        Assert.Equal(new[] { "saved", "session 1", "session 2" }, list.Items.Cast<ListViewItem>().Select(row => row.Text));
        Assert.True(store.SetPinned(store.Items.ToArray(), true));
        Assert.Equal(3, list.Items.Count);
        form.ClearTemporary();
        Assert.Equal(3, store.Items.Count);
        Assert.All(store.Items, row => Assert.True(row.Pinned));
        store.Changed -= form.RefreshItems;
    });

    [Fact]
    public void PinnedAndTemporaryFilesShareOneIndexWithoutPinningSiblings() => WithStore((store, root) =>
    {
        string a = Path.Combine(root, "a.md"), b = Path.Combine(root, "b.png"), c = Path.Combine(root, "C.xlsx");
        var pair = new ShelfItem { Paths = [a, b], Tags = "session" };
        Assert.True(store.Add(pair, false));
        Assert.True(store.Add(new ShelfItem { Paths = [b] }, true));
        Assert.Equal(2, store.Items.Count);
        Assert.True(store.Items[0].Pinned);
        Assert.Equal(b, Assert.Single(store.Items[0].Paths));
        Assert.False(pair.Pinned);
        Assert.Equal("session", pair.Tags);
        Assert.Equal(a, Assert.Single(pair.Paths));
        Assert.False(store.Add(new ShelfItem { Paths = [b.ToUpperInvariant()] }, false));
        Assert.False(store.Add(new ShelfItem { Paths = [b] }, true));
        Assert.True(store.Add(new ShelfItem { Paths = [b, a, c] }, false));
        Assert.Equal(c, Assert.Single(store.Items[2].Paths));
        using (var read = new ShelfStore(root, null))
            Assert.Equal(b, Assert.Single(Assert.Single(read.Items).Paths));
        Assert.True(store.Add(new ShelfItem { Paths = [a] }, true));
        Assert.Same(pair, store.Items[1]);
        Assert.Equal(3, store.Items.Count);
        Assert.Equal("session", store.Items[1].Tags);
        Assert.True(store.SetPinned(pair, false));
        Assert.False(store.Add(new ShelfItem { Paths = [a] }, false));
    });

    [Fact]
    public void PinningDuringRetentionKeepsOriginalTextAndCancelsExpiration() => WithStore((_, root) =>
    {
        using var store = new ShelfStore(root, null, TimeSpan.FromMilliseconds(25));
        var item = new ShelfItem { Text = "  多行\r\n  Δ 🌿  " };
        store.Add(item, false);
        store.Touch([item]);
        Assert.True(store.Add(new ShelfItem { Text = item.Text }, true));
        Assert.False(store.Add(new ShelfItem { Text = item.Text }, false));
        Assert.Same(item, Assert.Single(store.Items));
        Assert.True(store.SetPinned(item, false));
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 110) { Application.DoEvents(); Thread.Sleep(5); }
        Assert.Same(item, Assert.Single(store.Items));
        Assert.Equal("  多行\r\n  Δ 🌿  ", item.Text);
    });

    [Fact]
    public void FailedPinKeepsOrderAndDoesNotLoseStagedData() => WithStore((store, root) =>
    {
        var temp = new ShelfItem { Text = "first" };
        var second = new ShelfItem { Text = "second" };
        store.Add(temp, false);
        store.Add(second, false);
        Directory.CreateDirectory(Path.Combine(root, "shelf.json.tmp"));
        Assert.False(store.SetPinned(second, true));
        Assert.False(second.Pinned);
        Assert.Same(temp, store.Items[0]);
        Assert.Same(second, store.Items[1]);
        Assert.False(store.Add(new ShelfItem { Text = "do not report a failed save as pinned" }, true));
        Assert.Equal(2, store.Items.Count);
    });

    [Fact]
    public void UndoAfterRedropKeepsOneCopyAndRestoresOnlyTheOldPins() => WithStore((store, root) =>
    {
        string a = Path.Combine(root, "A.md"), b = Path.Combine(root, "B.pdf");
        var saved = new ShelfItem { Paths = [a], Name = "First" };
        const string note = "Pinned line\r\n  ✎";
        store.Add(saved, true);
        store.Add(new ShelfItem { Text = note }, true);
        store.Remove(store.Items.ToArray());
        store.Add(new ShelfItem { Text = note }, false);
        store.Add(new ShelfItem { Paths = [a, b] }, false);
        Assert.True(store.Undo());
        Assert.Equal(3, store.Items.Count);
        Assert.Same(saved, store.Items[0]);
        Assert.Equal(note, store.Items[1].Text);
        Assert.Equal(b, Assert.Single(store.Items[2].Paths));
        Assert.False(store.Items[2].Pinned);
        using var read = new ShelfStore(root, null);
        Assert.Equal(2, read.Items.Count);
        Assert.Equal(new[] { a }, read.Items.SelectMany(item => item.Paths));
    });

    [Fact]
    public void ClearingThenRepinningBeforeUndoDoesNotRecreateTemporaryCopies() => WithStore((store, root) =>
    {
        var batch = new ShelfItem { Paths = [Path.Combine(root, "saved.bin"), Path.Combine(root, "still temporary.bin")] };
        var note = new ShelfItem { Text = "keep me" };
        store.Add(batch, false);
        store.Add(note, false);
        store.Remove(store.Items.ToArray());
        store.Add(new ShelfItem { Paths = [batch.Paths[0]] }, true);
        store.Add(new ShelfItem { Text = note.Text }, true);
        Assert.True(store.Undo());
        Assert.Equal(3, store.Items.Count);
        Assert.Equal(2, store.Items.Count(entry => entry.Pinned));
        Assert.Equal(Path.Combine(root, "still temporary.bin"), Assert.Single(store.Items[2].Paths));
    });

    [Fact]
    public void ALongShelfRevealsTheActualRowForUngroupedFilesAndExistingPins() => WithStore((store, root) =>
    {
        store.Settings.GroupMultipleFiles = false;
        for (int i = 0; i < 45; i++) store.Add(new ShelfItem { Text = $"Note {i}" }, false);
        using var form = Open(store);
        store.Changed += form.RefreshItems;
        var list = Find<ListView>(form, "ShelfItems");
        Application.DoEvents();
        string a = Path.Combine(root, "first.txt"), b = Path.Combine(root, "last.txt");
        Assert.True(form.Stage(new ShelfItem { Paths = [a, b] }, false));
        Application.DoEvents();
        Assert.Equal(47, list.Items.Count);
        Assert.True(list.ClientRectangle.IntersectsWith(list.Items[46].Bounds));
        Assert.True(form.Stage(new ShelfItem { Paths = [b] }, true));
        Application.DoEvents();
        Assert.Equal(47, list.Items.Count);
        Assert.True(list.ClientRectangle.IntersectsWith(list.Items[0].Bounds));
        Assert.Equal(b, Assert.Single(((ShelfItem)list.Items[0].Tag!).Paths));
        store.Changed -= form.RefreshItems;
    });

    private static void RowClick(ListView list, bool remove)
    {
        var bounds = list.Items[0].Bounds;
        int x = remove ? bounds.Right - ShelfPlacement.Pixels(16, list.DeviceDpi) : bounds.Left + 40;
        int position = x | ((bounds.Top + bounds.Height / 2) << 16);
        // A native ListView starts a nested message loop on button-down. Queue
        // the whole click before pumping so it can consume the release.
        Assert.True(PostMessage(list.Handle, 0x0201, 1, position));
        Assert.True(PostMessage(list.Handle, 0x0202, 0, position));
        Application.DoEvents();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool PostMessage(nint window, int message, nint wParam, nint lParam);

    private static ShelfWindow Open(ShelfStore store)
    {
        var form = new ShelfWindow(store) { Opacity = 0, TopMost = false };
        form.Show();
        return form;
    }

    private static T Find<T>(Control parent, string name) where T : Control =>
        Assert.IsAssignableFrom<T>(Assert.Single(parent.Controls.Find(name, true)));
}
