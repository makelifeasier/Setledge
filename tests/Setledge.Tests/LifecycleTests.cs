using Xunit;
using static Setledge.Tests.RegressionTests;

namespace Setledge.Tests;

public class LifecycleTests
{
    [Fact]
    public void ApplicationExitCanDisposeTheContextMoreThanOnce() => WithStore((store, _) =>
    {
        using var app = new ShelfApplication(store, "Setledge-test-" + Guid.NewGuid(), false, false);
        app.ExitThread();
        app.Dispose();
    });

    [Fact]
    public void FilterAndSelectAllKeepOnlyVisibleRowsAndRestoreFocus() => WithStore((store, _) =>
    {
        store.Add(new ShelfItem { Text = "north pin" }, true);
        store.Add(new ShelfItem { Text = "south" }, false);
        store.Add(new ShelfItem { Text = "north 1" }, false);
        store.Add(new ShelfItem { Text = "north 2" }, false);
        using var form = new ShelfWindow(store);
        var list = (ListView)form.Controls.Find("ShelfItems", true).Single();
        var search = Descendants(form).OfType<TextBox>().Single(t => t.AccessibleName == "Search shelf");
        var handle = form.Handle;
        var rows = list.Handle;
        Assert.Single(Descendants(form).OfType<ListView>());
        Assert.Equal(4, list.Items.Count);
        list.Items[2].Selected = true;
        list.Items[2].Focused = true;
        search.Text = "north";
        Assert.Equal(3, list.Items.Count);
        Assert.Equal("north 1", list.SelectedItems.Cast<ListViewItem>().Single().Text);
        Assert.Equal("north 1", list.FocusedItem?.Text);
        form.SelectAllVisible();
        Assert.Equal(3, list.SelectedItems.Count);
        Assert.Single(list.SelectedItems.Cast<ListViewItem>(), row => ((ShelfItem)row.Tag!).Pinned);
        search.Clear();
        Assert.Equal(4, list.Items.Count);
        Assert.Equal(3, list.SelectedItems.Count);
        Assert.False(list.Items[1].Selected);

        static IEnumerable<Control> Descendants(Control parent) => parent.Controls.Cast<Control>()
            .SelectMany(child => new[] { child }.Concat(Descendants(child)));
    });

    [Theory]
    [InlineData("   😀 hello\r\nnext", "😀 hello")]
    [InlineData("\n\t中文\nsecond", "中文")]
    [InlineData("first\rsecond", "first")]
    [InlineData("first  ", "first  ")]
    [InlineData(" \r\n ", "Text")]
    public void PreviewPreservesOriginal(string text, string title)
    {
        var item = new ShelfItem { Text = text };
        Assert.Equal(title, item.Title);
        Assert.Same(text, item.Text);
        item.Text = "edited";
        Assert.Equal("edited", item.Title);
    }

    [Fact]
    public void BulkRetentionSkipsPinsAndUnrelatedRows() => WithStore((store, root) =>
    {
        using var shelf = new ShelfStore(root, null, TimeSpan.FromMilliseconds(25));
        shelf.Settings.GroupMultipleFiles = false;
        shelf.Add(new ShelfItem { Paths = Enumerable.Range(0, 500).Select(i => Path.Combine(root, $"{i}.txt")).ToArray() }, false);
        var pinned = new ShelfItem { Text = "saved" };
        shelf.Add(pinned, true);
        var batch = shelf.Items.ToArray();
        var other = new ShelfItem { Text = "unrelated" };
        shelf.Add(other, false);
        shelf.Touch(batch);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (shelf.Items.Count > 2 && clock.Elapsed < TimeSpan.FromSeconds(3))
        {
            Application.DoEvents();
            Thread.Sleep(10);
        }
        Assert.Equal(new[] { pinned, other }, shelf.Items);
    });
}
