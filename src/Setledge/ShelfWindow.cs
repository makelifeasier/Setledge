using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Setledge;

internal sealed partial class ShelfWindow : Form
{
    private readonly ShelfStore _store;
    private readonly ShelfList _list;
    private readonly SearchField _search = new() { AccessibleName = "Search shelf", BorderStyle = BorderStyle.None };
    private readonly Label _heading = new() { Text = "Setledge", AutoSize = true, Anchor = AnchorStyles.Left, Margin = Padding.Empty };
    private readonly Label _status = new() { AccessibleName = "Shelf status", AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty };
    private readonly Panel _searchBox = new() { Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 6) };
    private readonly RowStyle _searchRow = new(SizeType.Absolute, 56);
    private readonly ShelfActionButton _shelfTab;
    private readonly ShelfActionButton _collectionsButton;
    private readonly ShelfActionButton _stayOpen;
    private readonly ShelfActionButton _pin;
    private readonly ShelfActionButton _paste;
    private readonly ShelfActionButton _delete;
    private readonly ShelfActionButton _undo;
    private readonly ShelfActionButton _collect;
    private readonly ShelfActionButton _clear;
    private readonly ShelfActionButton _add;
    private readonly ShelfActionButton _resetSearch;
    private readonly TableLayoutPanel _shelfPage = new() { ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
    private readonly Panel _body = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _nav = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private ShelfItem[]? _dragSource;
    private bool _showingCollections;
    private bool _split;
    private bool _arranging;
    private Font? _small;
    private Font? _labelFont;
    private readonly SemaphoreSlim _shellLookups = new(2);
    private readonly ToolTip _tips = new();
    private ShelfPalette _palette;
    private CollectionPane? _collections;
    private Font? _family;
    private Font? _headingFont;
    private bool _hasUndo;
    private int _modalDepth;
    private bool _refreshing;
    private int _pinnedCount;
    private bool _menuOpen;
    private string? _notice;

    internal event Action? SettingsChanged;
    internal event Action? HideRequested;
    internal bool Busy => _modalDepth != 0 || InternalDrag || _menuOpen || _collections?.Busy == true || _list.GestureActive;
    internal bool WindowPinned { get; private set; }
    internal bool InternalDrag { get; private set; }
    internal bool CollectionDragActive => _collections?.Transferring == true;
    private PasteDestination _pasteTarget;

    internal void RememberDestination(nint handle, bool reset = false)
    {
        // Returning from our editor or a context menu must not replace the external target.
        _pasteTarget = _pasteTarget.ActivatedFrom(PasteDestination.Capture(handle), reset);
    }

    protected override bool ShowWithoutActivation => true;

    private readonly Action<DataObject> _copy;

    internal ShelfWindow(ShelfStore store)
        : this(store, data => Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 30)) { }

    internal ShelfWindow(ShelfStore store, Action<DataObject> copy)
    {
        _store = store;
        _copy = copy;
        _palette = ShelfPalette.From(store.Settings.Theme);
        Text = "Setledge";
        ClientSize = new Size(400, 570);
        MinimumSize = new Size(320, 390);
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        ShowInTaskbar = false;
        Padding = new Padding(Px(16), Px(8), Px(16), Px(8));
        DoubleBuffered = true;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(39)));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(35)));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        Controls.Add(layout);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = Padding.Empty };
        header.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Px(30)));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var mark = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty, Cursor = Cursors.SizeAll };
        mark.Paint += (_, e) => ShelfIcons.Draw(e.Graphics, ShelfGlyph.Mark,
            new Rectangle(0, (mark.Height - Px(22)) / 2, Px(22), Px(22)), _palette.Accent);
        mark.MouseDown += BeginTitleMove;
        _stayOpen = IconButton("Keep open", ShelfGlyph.Pin, ToggleWindowPin);
        var settings = IconButton("Settings", ShelfGlyph.Settings, EditSettings);
        var hide = IconButton("Hide", ShelfGlyph.Hide, RequestHide, "Hide shelf  ·  Esc");
        header.Controls.Add(mark, 0, 0);
        header.Controls.Add(_heading, 1, 0);
        header.Controls.Add(ActionStrip(_stayOpen, settings, hide), 2, 0);
        InitializeWindowChrome(header);
        layout.Controls.Add(header, 0, 0);

        _shelfTab = PageTab("Shelf", false);
        _collectionsButton = PageTab("Collections", true);
        _nav.Controls.AddRange([_shelfTab, _collectionsButton]);
        _nav.Resize += (_, _) => PlaceTabs();
        _nav.Paint += (_, e) => DrawRule(e.Graphics, _nav.Width, _nav.Height - 1);
        layout.Controls.Add(_nav, 0, 1);
        _store.CollectionsChanged += PlaceTabs;
        layout.Controls.Add(_body, 0, 2);
        _body.Controls.Add(_shelfPage);
        _shelfPage.Enter += (_, _) => { if (_split) _showingCollections = false; };
        _body.Resize += (_, _) => ArrangePages();
        _body.Paint += (_, e) =>
        {
            if (!_split) return;
            using var line = new Pen(_palette.Divider);
            int x = _body.Width / 2;
            e.Graphics.DrawLine(line, x, Px(8), x, _body.Height);
        };
        _shelfPage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _shelfPage.RowStyles.Add(_searchRow);
        _shelfPage.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _shelfPage.RowStyles.Add(new RowStyle(SizeType.Absolute, Px(38)));

        _resetSearch = IconButton("Clear search", ShelfGlyph.Remove, () => { _search.Clear(); _search.Focus(); });
        _resetSearch.Visible = false;
        _searchBox.Margin = new Padding(0, Px(12), 0, Px(6));
        _searchBox.Controls.AddRange([_search, _resetSearch]);
        _searchBox.Paint += PaintSearch;
        _searchBox.Resize += (_, _) => PlaceSearch();
        _searchBox.Click += (_, _) => _search.Focus();
        _search.GotFocus += (_, _) => _searchBox.Invalidate(true);
        _search.LostFocus += (_, _) => _searchBox.Invalidate(true);
        _search.TextChanged += (_, _) =>
        {
            _notice = null;
            _resetSearch.Visible = _search.TextLength != 0;
            _searchBox.Invalidate();
            RefreshItems();
        };
        _add = IconButton("Add and pin", ShelfGlyph.Add, ShowAddMenu, "Add files or a folder  ·  Drop here to pin");
        _add.Name = "AddAndPin";
        _add.Margin = new Padding(Px(6), Px(6), 0, 0);
        _add.Anchor = AnchorStyles.Right;
        _add.AllowDrop = true;
        _add.DragEnter += PinFeedback;
        _add.DragOver += PinFeedback;
        _add.DragLeave += (_, _) => HighlightPinTarget(false);
        _add.DragDrop += (_, args) =>
        {
            HighlightPinTarget(false);
            ReceiveDrop(true, args);
        };
        var searchBar = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        searchBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        searchBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        searchBar.Controls.Add(_searchBox, 0, 0);
        searchBar.Controls.Add(_add, 1, 0);
        _shelfPage.Controls.Add(searchBar, 0, 0);

        _pin = IconButton("Pin", ShelfGlyph.Pin, ToggleItemPins);
        _paste = IconButton("Paste selected items", ShelfGlyph.Paste, PasteSelection, "Paste into the previous app  ·  Ctrl+Enter");
        _delete = IconButton("Delete selected", ShelfGlyph.Clear, () => Remove(Selection()), "Remove selected items  ·  Delete");
        _collect = IconButton("Add to collection", ShelfGlyph.Collect, CollectSelection);
        _undo = IconButton("Undo delete", ShelfGlyph.Undo, Undo, "Undo removal  ·  Ctrl+Z");
        _clear = IconButton("Clear temporary items", ShelfGlyph.Clear, ClearTemporary, "Clear unpinned items  ·  Pinned items stay");
        _list = new ShelfList(this);
        _shelfPage.Controls.Add(_list.Surface, 0, 1);

        var footer = new TableLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = 2, RowCount = 1 };
        footer.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        footer.Controls.Add(_status, 0, 0);
        footer.Controls.Add(ActionStrip(_undo, _pin, _paste, _collect, _delete, _clear), 1, 0);
        footer.Padding = new Padding(0, 1, 0, 0);
        footer.Paint += (_, e) => DrawRule(e.Graphics, footer.Width, 0);
        _shelfPage.Controls.Add(footer, 0, 2);
        ApplyAppearance();
        ArrangePages();
        RefreshItems();
    }

    private int Px(int logical) => ShelfPlacement.Pixels(logical, DeviceDpi);

    private void DrawRule(Graphics g, int width, int y)
    {
        using var rule = new Pen(_palette.Divider);
        g.DrawLine(rule, 0, y, width, y);
    }

    private ShelfActionButton IconButton(string title, ShelfGlyph glyph, Action action, string? hint = null) =>
        ShelfActionButton.IconButton(title, glyph, action, _tips, hint);

    internal static FlowLayoutPanel ActionStrip(params Control[] buttons)
    {
        var bar = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty,
            WrapContents = false, Anchor = AnchorStyles.Right
        };
        bar.Controls.AddRange(buttons);
        return bar;
    }

    private ShelfActionButton PageTab(string label, bool groups)
    {
        var tab = new ShelfActionButton
        {
            Text = label, Style = ShelfButtonStyle.Tab, Active = !groups, AllowDrop = true,
            AccessibleRole = AccessibleRole.PageTab, FlatStyle = FlatStyle.Flat, Margin = Padding.Empty
        };
        tab.Click += (_, _) => SwitchPage(groups);
        tab.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (Keys.Left or Keys.Right)) return;
            SwitchPage(!groups);
            (groups ? _shelfTab : _collectionsButton).Focus();
            e.Handled = true;
        };
        void Target(bool over)
        {
            if (tab.DropTarget == over) return;
            tab.DropTarget = over;
            if (groups && !_showingCollections)
            {
                if (over) _status.Text = _store.Collections.Count == 0 ? "Start a collection" :
                    $"Add to {_collections?.CurrentName ?? _store.Collections[0].Name}";
                else UpdateSelection();
            }
            tab.Invalidate();
        }
        void DragFeedback(object? sender, DragEventArgs args)
        {
            var allowed = groups ? !CollectionDragActive : !InternalDrag;
            bool accept = allowed && (args.AllowedEffect & DragDropEffects.Copy) != 0 && OleTransfer.CanRead(args.Data);
            args.Effect = accept ? DragDropEffects.Copy : DragDropEffects.None;
            Target(accept);
        }
        tab.DragEnter += DragFeedback;
        tab.DragOver += DragFeedback;
        tab.DragLeave += (_, _) => Target(false);
        tab.DragDrop += (_, e) =>
        {
            DragFeedback(tab, e);
            Target(false);
            if (e.Effect != DragDropEffects.Copy) return;
            e.Effect = DragDropEffects.None;
            if (OleTransfer.Read(e.Data) is not { } item) return;
            // An in-app transfer can keep each text as a separate entry instead of
            // flattening the OLE text batch into one string.
            IReadOnlyList<ShelfItem> incoming = _dragSource ?? [item];
            if (groups ? Collections.AddItems(incoming) : Stage(item, false))
            {
                e.Effect = DragDropEffects.Copy;
                // Keep the source and target handles live until the native drop unwinds.
                BeginInvoke(() => SwitchPage(groups));
            }
        };
        return tab;
    }

    private void PlaceTabs()
    {
        if (_labelFont is null || _nav.Width < 2) return;
        int x = 0;
        void Place(ShelfActionButton tab, int count, string tip)
        {
            tab.Caption = $"{count}";
            tab.AccessibleName = $"{tab.Text}, {count}";
            _tips.SetToolTip(tab, tip);
            int width = TextRenderer.MeasureText(tab.Text, _labelFont).Width + TextRenderer.MeasureText(tab.Caption, _small).Width + Px(34);
            tab.SetBounds(x, 0, Math.Max(1, Math.Min(_nav.Width - x, width)), Math.Max(1, _nav.Height - 1));
            x += width + Px(8);
            tab.Invalidate();
        }
        Place(_shelfTab, _store.Items.Count, "Shelf  ·  Ctrl+1");
        if (_split) x = _nav.Width / 2 + Px(12);
        Place(_collectionsButton, _store.Collections.Count, _store.Collections.Count == 0
            ? "Drop to start a collection  ·  Ctrl+2" : "Drop to add to the current collection  ·  Ctrl+2");
    }

    private CollectionPane Collections
    {
        get
        {
            if (_collections is null)
            {
                _collections = new CollectionPane(_store, Selection, () => _dragSource, _copy) { Visible = false };
                _collections.Enter += (_, _) => { if (_split) _showingCollections = true; };
                _body.Controls.Add(_collections);
                _collections.ApplyAppearance(_palette, _family!, _small!, _labelFont!);
            }
            return _collections;
        }
    }

    internal void ShowCollections() => SwitchPage(true);
    internal void ShowShelf() => SwitchPage(false);

    private void SwitchPage(bool groups)
    {
        _showingCollections = groups;
        ArrangePages();
        if (_split && Visible && MouseButtons == MouseButtons.None)
        {
            if (groups) Collections.FocusGroup();
            else _search.Focus();
        }
    }

    private void ArrangePages()
    {
        if (_arranging || _labelFont is null || _body.Width < 1) return;
        _arranging = true;
        _body.SuspendLayout();
        try
        {
            var wide = _body.Width >= Px(680);
            if (_split != wide)
            {
                _split = wide;
                if (_notice is null && _store.Items.Count == 0) _status.Text = EmptyShelfHint;
                PlaceTabs();
                _body.Invalidate();
            }
            _shelfTab.Active = _split || !_showingCollections;
            _collectionsButton.Active = _split || _showingCollections;
            _nav.Invalidate(true);
            int width = _split ? _body.Width / 2 - Px(12) : _body.Width;
            _shelfPage.SetBounds(0, 0, width, _body.Height);
            if (_split || _showingCollections)
            {
                var pane = Collections;
                pane.SetBounds(_body.Width - width, 0, width, _body.Height);
                pane.Show();
            }
            else _collections?.Hide();
            _shelfPage.Visible = _split || !_showingCollections;
        }
        finally
        {
            _body.ResumeLayout(true);
            _arranging = false;
        }
    }

    private void CollectSelection()
    {
        if (Selection().Length == 0) return;
        ShowCollections();
        Collections.ChooseDestination();
    }

    private void PinFeedback(object? sender, DragEventArgs args)
    {
        bool accept = CanAccept(args);
        args.Effect = accept ? DragDropEffects.Copy : DragDropEffects.None;
        HighlightPinTarget(accept);
    }

    private void HighlightPinTarget(bool active)
    {
        if (_add.DropTarget == active) return;
        _add.DropTarget = active;
        _add.Glyph = active ? ShelfGlyph.Pin : ShelfGlyph.Add;
        _add.Invalidate();
        if (active) _status.Text = "Drop to keep after restart";
        else UpdateSelection();
    }

    private sealed class SearchField : TextBox
    {
        internal Color HintColor;
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg is not (0x000F or 0x0318) || TextLength != 0 || Focused) return;
            using var g = m.Msg == 0x0318 && m.WParam != 0 ? Graphics.FromHdc(m.WParam) : CreateGraphics();
            TextRenderer.DrawText(g, Width > Font.Height * 10 ? "Search files, text or tags" : "Search", Font,
                ClientRectangle, HintColor, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
        }
    }

    private void PaintSearch(object? sender, PaintEventArgs e)
    {
        var bounds = _searchBox.ClientRectangle;
        ShelfVisual.FillRounded(e.Graphics, bounds, Px(9), _palette.Well, _search.Focused ? _palette.Accent : null);
        ShelfIcons.Draw(e.Graphics, ShelfGlyph.Search, new Rectangle(Px(11), (bounds.Height - Px(17)) / 2, Px(17), Px(17)), _palette.Muted);
        if (_search.TextLength == 0 && bounds.Width > Px(310))
            TextRenderer.DrawText(e.Graphics, "Ctrl+F", _small, new Rectangle(bounds.Right - Px(62), 0, Px(50), bounds.Height),
                _palette.Muted, TextFormatFlags.SingleLine | TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
    }

    private void PlaceSearch()
    {
        int height = _searchBox.Height;
        _resetSearch.SetBounds(_searchBox.Width - Px(35), (height - Px(30)) / 2, Px(30), Px(30));
        _search.SetBounds(Px(36), Math.Max(2, (height - _search.PreferredHeight) / 2),
            Math.Max(1, _searchBox.Width - Px(_searchBox.Width > Px(310) ? 102 : 76)), _search.PreferredHeight);
    }

    private void ApplyAppearance()
    {
        var oldFamily = _family;
        var oldHeading = _headingFont;
        var oldLabel = _labelFont;
        var oldSmall = _small;
        _palette = ShelfPalette.From(_store.Settings.Theme);
        _family = ShelfPalette.CreateFont(_store.Settings.FontFamily, Math.Clamp(_store.Settings.FontSize, 8, 20));
        _headingFont = ShelfPalette.CreateFont(_family.Name, Math.Clamp(_family.Size + 2, 13, 16), FontStyle.Bold);
        _small = ShelfPalette.CreateFont(_family.Name, Math.Clamp(_family.Size - 1.5f, 9, 11));
        _labelFont = ShelfPalette.CreateFont(_family.Name, Math.Clamp(_family.Size - 1, 9, 11), FontStyle.Bold);
        SuspendLayout();
        Font = _family;
        _heading.Font = _headingFont;
        LayoutAppearance(this);
        _shelfTab.Font = _collectionsButton.Font = _labelFont;
        _shelfTab.CountFont = _collectionsButton.CountFont = _small;
        _list.ApplyAppearance(_palette, _family);
        _collections?.ApplyAppearance(_palette, _family, _small, _labelFont);
        _search.BackColor = _resetSearch.BackColor = _palette.Well;
        _search.Font = _family;
        _search.HintColor = _palette.Muted;
        _status.Font = _small;
        _status.ForeColor = _palette.Muted;
        _searchRow.Height = Math.Max(Px(56), _search.PreferredHeight + Px(30));
        int required = Px(74 + 16 + 38 + 12) + (int)_searchRow.Height + 2 * _list.RowHeight;
        MinimumSize = new Size(Px(320), Math.Max(Px(390), required));
        PlaceSearch();
        PlaceTabs();
        ResumeLayout(true);
        oldFamily?.Dispose();
        oldHeading?.Dispose();
        oldSmall?.Dispose();
        oldLabel?.Dispose();
        Invalidate(true);
    }

    private void LayoutAppearance(Control parent)
    {
        if (parent == _collections) return;
        parent.BackColor = _palette.Window;
        parent.ForeColor = _palette.Text;
        if (parent is ShelfActionButton button)
        {
            button.Colors = _palette;
            if (button.Glyph != ShelfGlyph.None) button.Size = new Size(Px(32), Px(32));
        }
        foreach (Control control in parent.Controls) LayoutAppearance(control);
    }

    internal void RefreshItems()
    {
        if (IsDisposed) return;
        var selected = Selection().Select(item => item.Id).ToHashSet();
        var query = _search.Text.Trim();
        _pinnedCount = _store.Items.Count(item => item.Pinned);
        var matches = _store.Items.Where(item => SearchMatch(item, query));
        _refreshing = true;
        try
        {
            _list.SetItems(matches, selected, query.Length != 0);
        }
        finally { _refreshing = false; }
        if (_shelfTab.Caption != _store.Items.Count.ToString()) PlaceTabs();
        UpdateSelection();
    }

    private static bool SearchMatch(ShelfItem item, string query)
    {
        if (query.Length == 0) return true;
        return item.Title.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || item.Detail.Contains(query, StringComparison.CurrentCultureIgnoreCase)
            || (item.Text?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false)
            || item.Paths.Any(path => path.Contains(query, StringComparison.CurrentCultureIgnoreCase));
    }

    internal void Notify(string message)
    {
        if (IsDisposed) return;
        _notice = message;
        _status.Text = message;
        if (_showingCollections && !_split) _collections?.Report(message);
    }

    private ShelfItem[] Selection() => _list.SelectedItems.Cast<ListViewItem>()
        .Select(row => (ShelfItem)row.Tag!).ToArray();

    internal void SelectAllVisible()
    {
        _refreshing = true;
        _list.BeginUpdate();
        try
        {
            foreach (ListViewItem row in _list.Items) row.Selected = true;
        }
        finally
        {
            _list.EndUpdate();
            _refreshing = false;
        }
        SelectionChanged();
    }

    private void SelectionChanged()
    {
        if (_refreshing) return;
        _notice = null;
        UpdateSelection();
    }

    private string EmptyShelfHint => _split ? "Drag between the two views" : "Pin items to keep them after restart";

    private void UpdateSelection()
    {
        var selected = Selection();
        var any = selected.Length > 0;
        _delete.Visible = _pin.Visible = _paste.Visible = _collect.Visible = any;
        bool unpin = any && selected.All(item => item.Pinned);
        _pin.Glyph = unpin ? ShelfGlyph.Unpin : ShelfGlyph.Pin;
        _pin.AccessibleName = unpin ? "Unpin selected items" : "Pin selected items";
        _tips.SetToolTip(_pin, _pin.AccessibleName + "  ·  Ctrl+P");
        _pin.Invalidate();
        _undo.Visible = _hasUndo;
        int pinned = _pinnedCount;
        int temporary = _store.Items.Count - pinned;
        _clear.Visible = !any && temporary > 0 && _search.TextLength == 0;
        _status.Text = _notice ?? (any ? $"{selected.Length} selected"
            : _search.TextLength > 0 ? $"{_list.Items.Count} of {_store.Items.Count} items"
            : _store.Items.Count == 0 ? EmptyShelfHint
            : pinned == 0 ? "Click to copy   ·   Right-click to edit"
            : temporary == 0 ? $"{pinned} pinned"
            : $"{pinned} pinned   ·   {temporary} temporary");
        _collections?.RefreshSelection();
    }

    private void ToggleWindowPin()
    {
        WindowPinned = !WindowPinned;
        _stayOpen.Active = WindowPinned;
        _stayOpen.Invalidate();
        _stayOpen.AccessibleName = WindowPinned ? "Allow shelf to auto-hide" : "Keep shelf open";
        Notify(WindowPinned ? "Shelf stays open." : "Auto-hide is on.");
    }

    private void RequestHide()
    {
        WindowPinned = false;
        _stayOpen.Active = false;
        _stayOpen.Invalidate();
        _stayOpen.AccessibleName = "Keep shelf open";
        HideRequested?.Invoke();
    }

    internal void AddPaths(bool folder)
    {
        ShowShelf();
        _modalDepth++;
        try
        {
            if (folder)
            {
                using var choose = new FolderBrowserDialog { Description = "Choose a folder to pin", UseDescriptionForTitle = true };
                if (choose.ShowDialog(this) == DialogResult.OK)
                    Stage(new ShelfItem { Paths = [choose.SelectedPath] }, pinned: true);
                return;
            }
            using var files = new OpenFileDialog { Title = "Choose files to pin", Multiselect = true, CheckFileExists = true, RestoreDirectory = true };
            if (files.ShowDialog(this) == DialogResult.OK)
                Stage(new ShelfItem { Paths = files.FileNames }, pinned: true);
        }
        finally { _modalDepth--; }
    }

    private void ShowAddMenu()
    {
        var menu = new ContextMenuStrip { BackColor = _palette.Surface, ForeColor = _palette.Text, ShowImageMargin = false };
        menu.Renderer = new ToolStripProfessionalRenderer(new ShelfMenuColors(_palette));
        menu.Items.Add("Pin files…", null, (_, _) => AddPaths(false));
        menu.Items.Add("Pin folder…", null, (_, _) => AddPaths(true));
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; BeginInvoke(menu.Dispose); };
        menu.Show(_add, new Point(0, _add.Height));
    }

    internal void EditSettings()
    {
        _modalDepth++;
        try
        {
            using var dialog = new ShelfPreferences(_store.Settings, _palette);
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            dialog.Apply(_store.Settings);
            var saved = _store.Save();
            ApplyAppearance();
            SettingsChanged?.Invoke();
            if (saved) Notify("Settings saved.");
        }
        finally { _modalDepth--; }
    }

    private void ToggleItemPins()
    {
        TogglePins(Selection());
    }

    private void TogglePins(IReadOnlyList<ShelfItem> items)
    {
        bool pin = items.Any(item => !item.Pinned);
        if (!_store.SetPinned(items, pin)) return;
        _list.Reveal(items[0].Id);
        Notify(pin ? "Pinned  ·  Kept after restart" : "Unpinned  ·  Temporary");
    }

    private void Remove(IReadOnlyList<ShelfItem> items)
    {
        if (items.Count == 0) return;
        _hasUndo = true;
        _store.Remove(items);
        Notify(items.Count == 1 ? "Item removed  ·  Ctrl+Z to undo" : $"Removed {items.Count}  ·  Ctrl+Z to undo");
    }

    internal void ClearTemporary() => Remove(_store.Items.Where(item => !item.Pinned).ToArray());

    private void Undo()
    {
        _hasUndo = false;
        if (!_store.Undo()) return;
        Notify("Restored the deleted items.");
    }

    private void EditItem(ShelfItem item)
    {
        _modalDepth++;
        try
        {
            using var dialog = new ShelfItemEditor(item, _palette, Font) { TopMost = TopMost };
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            dialog.Apply(item);
            var saved = !item.Pinned || _store.Save();
            RefreshItems();
            if (saved) Notify("Item updated.");
        }
        finally { _modalDepth--; }
    }

    private void PasteSelection()
    {
        var selected = Selection();
        if (!CanTransfer(selected)) return;
        if (!_pasteTarget.IsCurrent)
        {
            Notify("Open the destination app before pasting.");
            return;
        }
        if (OleTransfer.Paste(_pasteTarget, selected))
            RequestHide();
        else
            Notify("Could not paste into the destination app.");
    }

    private void CopySelection()
    {
        var selected = Selection();
        if (!CanTransfer(selected) || OleTransfer.Write(selected) is not { } data) return;
        try
        {
            _copy(data);
            Notify("Copied to the clipboard.");
        }
        catch (ExternalException)
        {
            Notify("The clipboard is busy. Try again.");
        }
    }

    private bool CanTransfer(ShelfItem[] items)
    {
        if (items.Length == 0) return false;
        if (items.Length == 1 || items.All(item => item.Paths.Length > 0) || items.All(item => item.Text is not null)) return true;
        Notify("Select files together, text together, or one image at a time.");
        return false;
    }

    private void StartOutgoingDrag()
    {
        var selected = Selection();
        if (!CanTransfer(selected) || OleTransfer.Write(selected) is not { } data) return;
        var modifiers = ModifierKeys;
        var move = selected.All(item => !item.Pinned && item.Paths.Length > 0)
            && (modifiers & Keys.Control) == 0
            && ((modifiers & Keys.Shift) != 0 || _store.Settings.DefaultDragEffect == "Move");
        _dragSource = selected;
        InternalDrag = true;
        try
        {
            var effect = DoDragDrop(data, move ? DragDropEffects.Move : DragDropEffects.Copy);
            if ((effect & (DragDropEffects.Copy | DragDropEffects.Move)) != 0)
            {
                _store.Touch(selected);
                Notify(effect.HasFlag(DragDropEffects.Move) ? "Dropped with Move." : "Dropped with Copy.");
            }
        }
        catch (ExternalException)
        {
            Notify("The drag could not be completed.");
        }
        finally { InternalDrag = false; _dragSource = null; }
    }

    private bool CanAccept(DragEventArgs args) =>
        !InternalDrag && (args.AllowedEffect & DragDropEffects.Copy) != 0 && OleTransfer.CanRead(args.Data);

    private void ReceiveDrop(bool pinned, DragEventArgs args)
    {
        args.Effect = DragDropEffects.None;
        if (!CanAccept(args) || OleTransfer.Read(args.Data) is not { } item) return;
        if (Stage(item, pinned)) args.Effect = DragDropEffects.Copy;
    }

    internal bool Stage(ShelfItem item, bool pinned)
    {
        _notice = null;
        if (!_store.Add(item, pinned))
        {
            if (_notice is null) Notify("No new items to add.");
            return false;
        }
        if (_search.TextLength != 0) _search.Clear();
        // A split batch or a promoted existing row has a different ID from the drop.
        int added = (pinned ? _pinnedCount : _list.Items.Count) - 1;
        if (_list.IsHandleCreated && added >= 0) _list.Items[added].EnsureVisible();
        Notify(pinned ? "Pinned  ·  Kept after restart" : "Added to shelf  ·  Pin to keep");
        return true;
    }

    private async void OpenItem(ShelfItem item)
    {
        if (item.Paths.Length > 1)
        {
            ShowGroup(item);
            return;
        }
        if (item.Paths.Length == 1)
        {
            await OpenPathAsync(item.Paths[0], false);
            return;
        }
        EditItem(item);
    }

    private async Task OpenPathAsync(string path, bool reveal)
    {
        try
        {
            await Task.Run(() =>
            {
                var start = reveal
                    ? new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }
                    : new ProcessStartInfo(path) { UseShellExecute = true };
                using var process = Process.Start(start);
            });
        }
        catch (Exception error) when (error is Win32Exception or IOException or ArgumentException or InvalidOperationException or UnauthorizedAccessException)
        {
            Notify(reveal ? "Explorer could not locate this item." : "Windows could not open this item. Check its path.");
        }
    }

    private void ShowGroup(ShelfItem item)
    {
        _modalDepth++;
        try
        {
            using var dialog = new ShelfFileGroup(item, _palette, Font);
            if (dialog.ShowDialog(this) == DialogResult.OK && dialog.PathToOpen is { } path)
                _ = OpenPathAsync(path, false);
        }
        finally { _modalDepth--; }
    }

    private ContextMenuStrip MakeMenu(ShelfList list)
    {
        var menu = new ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false };
        menu.Opening += (_, e) =>
        {
            foreach (ToolStripItem previous in menu.Items.Cast<ToolStripItem>().ToArray())
                previous.Dispose();
            var item = list.CurrentItem;
            if (item is null) { e.Cancel = true; return; }
            menu.BackColor = _palette.Surface;
            menu.ForeColor = _palette.Text;
            menu.Renderer = new ToolStripProfessionalRenderer(new ShelfMenuColors(_palette));
            void Add(string label, Action action) => menu.Items.Add(label, null, (_, _) => action());

            if (item.Paths.Length > 0)
            {
                Add(item.Paths.Length > 1 ? "View files" : "Open", () => OpenItem(item));
                if (item.Paths.Length == 1) Add("Show in Explorer", () => _ = OpenPathAsync(item.Paths[0], true));
                Add("Copy paths", () => CopyPaths(item));
            }
            Add("Paste into previous app", PasteSelection);
            Add("Copy to clipboard", CopySelection);
            menu.Items.Add(new ToolStripSeparator());
            Add("Edit name, tags, or group…", () => EditItem(item));
            Add(item.Pinned ? "Unpin" : "Pin to keep", ToggleItemPins);
            Add("Move up", () => Reorder(item, -1));
            Add("Move down", () => Reorder(item, 1));
            if (item.Paths.Length > 1) Add("Split file group", () => _store.Split(item));
            menu.Items.Add(new ToolStripSeparator());
            Add("Delete", () => Remove(Selection()));
        };
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        return menu;
    }

    private void CopyPaths(ShelfItem item)
    {
        try
        {
            Clipboard.SetText(string.Join(Environment.NewLine, item.Paths));
            Notify("Copied the paths.");
        }
        catch (ExternalException) { Notify("The clipboard is busy. Try again."); }
    }

    private void Reorder(ShelfItem item, int direction)
    {
        _store.Move(item, direction);
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (keyData == (Keys.Control | Keys.Tab) || keyData == (Keys.Control | Keys.Shift | Keys.Tab) ||
            keyData == (Keys.Control | Keys.D1) || keyData == (Keys.Control | Keys.D2))
        {
            bool groups = keyData == (Keys.Control | Keys.D2) ||
                ((keyData & Keys.KeyCode) == Keys.Tab && !_showingCollections);
            SwitchPage(groups);
            (groups ? _collectionsButton : _shelfTab).Focus();
            return true;
        }
        if (keyData == (Keys.Control | Keys.F))
        {
            ShowShelf();
            _search.Focus();
            _search.SelectAll();
            return true;
        }
        if (keyData == Keys.Escape)
        {
            if (_collections?.Choosing == true) return base.ProcessCmdKey(ref msg, keyData);
            if (_showingCollections) { ShowShelf(); _shelfTab.Focus(); return true; }
            if (_list.CancelGesture()) return true;
            if (_search.TextLength > 0) _search.Clear();
            else RequestHide();
            return true;
        }
        if (_showingCollections || _collections?.ContainsFocus == true)
        {
            if (keyData == (Keys.Control | Keys.Z)) { Collections.UndoRemoval(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }
        if (keyData == (Keys.Control | Keys.Enter))
        {
            PasteSelection();
            return true;
        }
        if (!_search.Focused)
        {
            var current = _list.CurrentItem;
            switch (keyData)
            {
                case Keys.Delete: Remove(Selection()); return true;
                case Keys.Control | Keys.Z: Undo(); return true;
                case Keys.Control | Keys.C: CopySelection(); return true;
                case Keys.Control | Keys.P: ToggleItemPins(); return true;
                case Keys.Control | Keys.A:
                    SelectAllVisible();
                    return true;
                case Keys.Enter when current is not null && _list.Focused:
                    OpenItem(current);
                    return true;
                case Keys.F2 when current is not null: EditItem(current); return true;
                case Keys.Alt | Keys.Up when current is not null: Reorder(current, -1); return true;
                case Keys.Alt | Keys.Down when current is not null: Reorder(current, 1); return true;
            }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        ApplyAppearance();
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _store.CollectionsChanged -= PlaceTabs;
            _small?.Dispose();
            _labelFont?.Dispose();
            _tips.Dispose();
            _family?.Dispose();
            _headingFont?.Dispose();
        }
    }
}



internal sealed partial class ShelfWindow
{
    internal void ShowAbout()
    {
        _modalDepth++;
        try
        {
            var version = Application.ProductVersion;
            MessageBox.Show(this, $"Setledge {version}\n\nAn edge shelf for files, images, and text.\n\nCtrl+Shift+Y  Show shelf\nCtrl+1 / Ctrl+2  Shelf / Collections\nCtrl+F  Search\nCtrl+Enter  Paste selected items\nCtrl+P  Pin or unpin\nAlt+Up / Alt+Down  Reorder\nF2  Edit selected item\nDelete / Ctrl+Z  Remove / undo",
                "About Setledge", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally { _modalDepth--; }
    }


    private readonly record struct FileAppearance(Bitmap? Icon, string? Status);

    private static FileAppearance GetFileAppearance(string path, bool useIcon)
    {
        try { File.GetAttributes(path); }
        catch (FileNotFoundException) { return new(null, "Missing"); }
        catch (DirectoryNotFoundException) { return new(null, "Missing"); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new(null, "Unavailable");
        }

        if (!useIcon) return default;
        const uint iconAndSmall = 0x100 | 1;
        _ = SHGetFileInfo(path, 0, out var info, (uint)Marshal.SizeOf<ShellFileInfo>(), iconAndSmall);
        if (info.Icon == 0) return default;
        try
        {
            using var shellIcon = Icon.FromHandle(info.Icon);
            return new(shellIcon.ToBitmap(), null);
        }
        catch (ExternalException) { return default; }
        catch (ArgumentException) { return default; }
        finally { DestroyIcon(info.Icon); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellFileInfo
    {
        internal nint Icon;
        internal int ImageIndex;
        internal uint Attributes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        internal string DisplayName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)]
        internal string TypeName;
    }

    [DllImport("shell32.dll", EntryPoint = "SHGetFileInfoW", CharSet = CharSet.Unicode)]
    private static extern nint SHGetFileInfo(string path, uint attributes, out ShellFileInfo info, uint infoSize, uint flags);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(nint icon);

    private sealed class ShelfList : ListView
    {
        private readonly ShelfWindow _owner;
        private enum RowAction { None, Pin, Remove }
        private const string DropText = "Files, text or images";
        private readonly DropHint _empty;
        private readonly ColumnHeader _column;
        private readonly ToolTip _previewTip = new() { OwnerDraw = true, ShowAlways = true };
        private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 425 };
        private ListViewItem? _hoverRow;
        private ListViewItem? _hotRow;
        private RowAction _hotAction;
        private ShelfItem? _previewItem;
        private string _previewText = "";
        private readonly Dictionary<Guid, (byte[] Source, Bitmap Bitmap)> _thumbnails = [];
        private readonly Dictionary<Guid, (string[] Paths, FileAppearance Visual)> _fileAppearances = [];
        private ShelfPalette _colors;
        private Font? _detailFont;
        private ImageList? _rowSizes;
        private ShelfItem? _pressedItem;
        private HashSet<Guid>? _marqueeStart;
        private Point _pressedAt;
        private Rectangle _marquee;
        private Guid? _anchor;
        private bool _copyOnRelease;
        private RowAction _pressedAction;
        private bool _collapseOnRelease;
        private bool _toggleOffOnRelease;
        private bool _dropActive;
        private bool _resizeQueued;

        internal Panel Surface { get; } = new() { Dock = DockStyle.Fill, Padding = new Padding(2), Margin = new Padding(0, 0, 0, 6) };
        internal int RowHeight => (_rowSizes?.ImageSize.Height ?? Scale(50)) + Scale(4);
        internal bool GestureActive { get; private set; }
        internal ShelfItem? CurrentItem => FocusedItem?.Selected == true
            ? FocusedItem.Tag as ShelfItem
            : SelectedItems.Count > 0 ? SelectedItems[0].Tag as ShelfItem : null;

        internal ShelfList(ShelfWindow owner)
        {
            _owner = owner;
            Name = "ShelfItems";
            AccessibleName = "Shelf items";
            AccessibleDescription = "Click to copy. Right-click or press F2 to edit. Ctrl+P to pin or unpin. Shift+right-click for more actions.";
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            View = View.Details;
            BorderStyle = BorderStyle.None;
            HeaderStyle = ColumnHeaderStyle.None;
            FullRowSelect = true;
            MultiSelect = true;
            HideSelection = false;
            OwnerDraw = true;
            DoubleBuffered = true;
            _column = Columns.Add("Item");
            DrawItem += (_, e) => DrawRow(e.Graphics, e.Bounds, e.Item);
            DrawSubItem += (_, _) => { };
            DrawColumnHeader += (_, _) => { };
            ItemSelectionChanged += (_, _) => owner.SelectionChanged();
            MouseDown += SelectForContextMenu;
            MouseMove += (_, e) =>
            {
                var row = GetRow(e.Location);
                var action = HitAction(row, e.Location);
                if (_hotRow != row || _hotAction != action)
                {
                    _hotRow = row;
                    _hotAction = action;
                    Cursor = action != RowAction.None ? Cursors.Hand : Cursors.Default;
                    Invalidate();
                }
                if (action != RowAction.None) row = null;
                if (ReferenceEquals(row, _hoverRow)) return;
                HidePreview();
                _hoverRow = row;
                if (row is not null && e.Button == MouseButtons.None) _hoverTimer.Start();
            };
            _hoverTimer.Tick += (_, _) =>
            {
                _hoverTimer.Stop();
                if (_hoverRow is { } row && ReferenceEquals(row, GetRow(PointToClient(Cursor.Position))))
                    ShowPreview(row);
            };
            MouseLeave += (_, _) =>
            {
                _hotRow = null;
                _hotAction = RowAction.None;
                Cursor = Cursors.Default;
                HidePreview();
                Invalidate();
            };
            VisibleChanged += (_, _) => { if (!Visible) HidePreview(); };
            _previewTip.Popup += (_, e) => e.ToolTipSize = new Size(Scale(300), Scale(110));
            _previewTip.Draw += DrawPreview;
            ContextMenuStrip = owner.MakeMenu(this);

            _empty = new DropHint
            {
                Dock = DockStyle.Fill, Text = DropText, AccessibleName = "Drop files, text or images here", Name = "ShelfDropArea"
            };
            SizeChanged += (_, _) => QueueResizeColumn();
            Surface.Controls.Add(this);
            Surface.Controls.Add(_empty);
            foreach (var zone in new Control[] { Surface, _empty, this })
            {
                zone.AllowDrop = true;
                zone.DragEnter += DragOverZone;
                zone.DragOver += DragOverZone;
                zone.DragLeave += (_, _) => HighlightZone(false);
                zone.DragDrop += (_, e) =>
                {
                    HighlightZone(false);
                    owner.ReceiveDrop(false, e);
                };
            }
        }

        private sealed class DropHint : Label
        {
            internal ShelfPalette Colors;
            internal Font? Emphasis;
            internal bool Active;
            protected override void OnPaint(PaintEventArgs e)
            {
                int Px(int v) => ShelfPlacement.Pixels(v, DeviceDpi);
                var g = e.Graphics;
                g.Clear(Colors.Window);
                ShelfVisual.FillRounded(g, ClientRectangle, Px(10), Active ? Colors.Selected : Colors.Well,
                    Active ? Colors.Accent : null);
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                bool filtered = Text != DropText && !Active;
                int icon = Px(34);
                int gap = Px(11);
                int line = Emphasis!.Height + Px(5);
                int y = (Height - icon - gap - line - Font.Height) / 2;
                ShelfIcons.Draw(g, filtered ? ShelfGlyph.Search : ShelfGlyph.Tray,
                    new Rectangle((Width - icon) / 2, y, icon, icon), filtered ? Colors.Muted : Colors.Accent);
                y += icon + gap;
                TextRenderer.DrawText(g, filtered ? "No matches" : Active ? "Release to add" : "Drop here", Emphasis,
                    new Rectangle(0, y, Width, line), Colors.Text, flags);
                TextRenderer.DrawText(g, filtered ? "Try another search" : DropText, Font,
                    new Rectangle(0, y + line, Width, Font.Height), Colors.Muted, flags);
            }
        }

        private void DragOverZone(object? sender, DragEventArgs args)
        {
            var accept = _owner.CanAccept(args);
            args.Effect = accept ? DragDropEffects.Copy : DragDropEffects.None;
            HighlightZone(accept);
        }

        private void HighlightZone(bool active)
        {
            if (_dropActive == active) return;
            _dropActive = active;
            Surface.BackColor = active && Items.Count > 0 ? _colors.Accent : _colors.Window;
            _empty.Active = active;
            _empty.Invalidate();
            if (active) _owner._status.Text = "Drop on + to pin";
            else _owner.UpdateSelection();
        }

        internal void ApplyAppearance(ShelfPalette colors, Font font)
        {
            _colors = colors;
            BackColor = colors.Surface;
            _empty.BackColor = colors.Window;
            _empty.Colors = colors;
            _empty.Font = _owner._small;
            _empty.Emphasis = _owner._headingFont;
            ForeColor = colors.Text;
            _empty.ForeColor = colors.Muted;
            Surface.BackColor = colors.Window;
            var previous = _detailFont;
            _detailFont = ShelfPalette.CreateFont(font.Name, Math.Clamp(font.Size - 1.5f, 8, 13));
            previous?.Dispose();

            var oldRowSizes = _rowSizes;
            _rowSizes = new ImageList { ImageSize = new Size(1, Math.Min(256, Math.Max(Scale(48), Font.Height + _detailFont.Height + Scale(15)))) };
            using (var blank = new Bitmap(1, _rowSizes.ImageSize.Height))
            {
                _rowSizes.Images.Add(blank);
                _ = _rowSizes.Handle;
            }
            SmallImageList = _rowSizes;
            oldRowSizes?.Dispose();
            ResizeColumn();
            Invalidate();
        }

        internal void SetItems(IEnumerable<ShelfItem> items, HashSet<Guid> selection, bool filtered)
        {
            HidePreview();
            _hotRow = null;
            _hotAction = RowAction.None;
            var newItems = items.ToArray();
            var focused = CurrentItem?.Id;
            var top = IsHandleCreated && Items.Count > 0 ? TopItem?.Index ?? 0 : 0;
            var oldItems = Items.Cast<ListViewItem>().ToArray();
            var currentIds = newItems.Select(item => item.Id).ToHashSet();
            foreach (var id in _thumbnails.Keys.Where(id => !currentIds.Contains(id)).ToArray())
            {
                _thumbnails[id].Bitmap.Dispose();
                _thumbnails.Remove(id);
            }
            foreach (var id in _fileAppearances.Keys.Where(id => !currentIds.Contains(id)).ToArray())
            {
                _fileAppearances[id].Visual.Icon?.Dispose();
                _fileAppearances.Remove(id);
            }
            var sameRows = oldItems.Length == newItems.Length
                && oldItems.Select(row => row.Tag).SequenceEqual(newItems.Cast<object>());
            BeginUpdate();
            try
            {
                if (sameRows)
                {
                    foreach (var row in oldItems)
                        row.Text = ((ShelfItem)row.Tag!).Title;
                }
                else
                {
                    Items.Clear();
                    var rows = new ListViewItem[newItems.Length];
                    for (var i = 0; i < newItems.Length; i++)
                    {
                        var item = newItems[i];
                        var row = new ListViewItem(item.Title, 0) { Tag = item };
                        if (selection.Contains(item.Id)) row.Selected = true;
                        rows[i] = row;
                    }
                    Items.AddRange(rows);
                    if (focused.HasValue)
                    {
                        var index = Array.FindIndex(newItems, item => item.Id == focused);
                        if (index >= 0) rows[index].Focused = true;
                    }
                    if (Items.Count > 0 && IsHandleCreated)
                        TopItem = Items[Math.Min(top, Items.Count - 1)];
                }
                _empty.Text = filtered ? "No matches" : DropText;
                _empty.Visible = newItems.Length == 0;
                Visible = newItems.Length > 0;
            }
            finally { EndUpdate(); }
            ResizeColumn();
            Invalidate();
        }

        internal void Reveal(Guid id)
        {
            if (!IsHandleCreated || Items.Count == 0) return;
            var row = Items.Cast<ListViewItem>().FirstOrDefault(item => ((ShelfItem)item.Tag!).Id == id);
            row?.EnsureVisible();
        }

        // Recompute after Windows has updated both scroll bars. Coalesce resize bursts.
        private void QueueResizeColumn()
        {
            if (!IsHandleCreated || _resizeQueued) return;
            _resizeQueued = true;
            BeginInvoke(() =>
            {
                _resizeQueued = false;
                if (!IsDisposed) ResizeColumn();
            });
        }

        private void ResizeColumn()
        {
            if (_column is null) return;
            var reserved = (long)Items.Count * RowHeight > Height ? SystemInformation.VerticalScrollBarWidth : 0;
            var width = Math.Max(1, Math.Min(ClientSize.Width, Width - reserved));
            if (_column.Width != width) _column.Width = width;
        }

        private int Scale(int logical) => logical * DeviceDpi / 96;
        private Rectangle ActionBounds(Rectangle row, RowAction action)
        {
            int width = Scale(30);
            int right = Math.Min(row.Right, ClientSize.Width) - Scale(2);
            return new Rectangle(right - width * (action == RowAction.Pin ? 2 : 1), row.Y + Scale(4),
                width, Math.Max(1, row.Height - Scale(8)));
        }

        private RowAction HitAction(ListViewItem? row, Point at)
        {
            if (row is null) return RowAction.None;
            if (ActionBounds(row.Bounds, RowAction.Remove).Contains(at)) return RowAction.Remove;
            return ActionBounds(row.Bounds, RowAction.Pin).Contains(at) ? RowAction.Pin : RowAction.None;
        }

        private void DrawRow(Graphics graphics, Rectangle bounds, ListViewItem row)
        {
            if (row.Tag is not ShelfItem item || bounds.Width < Scale(44)) return;
            bounds.Width = Math.Min(bounds.Width, ClientSize.Width);
            using var back = new SolidBrush(_colors.Surface);
            graphics.FillRectangle(back, bounds);
            if (row.Selected || row == _hotRow)
                ShelfVisual.FillRounded(graphics, Rectangle.Inflate(bounds, 0, -Scale(1)), Scale(8),
                    row.Selected ? _colors.Selected : _colors.Hover);
            var leading = new Rectangle(bounds.Left + Scale(10), bounds.Y + (bounds.Height - Scale(30)) / 2, Scale(30), Scale(30));
            var file = FileVisual(item);
            DrawLeading(graphics, leading, item, file.Icon);
            var pin = ActionBounds(bounds, RowAction.Pin);
            var remove = ActionBounds(bounds, RowAction.Remove);
            var imageRight = leading.Right + Scale(9);
            var width = Math.Max(1, pin.Left - imageRight - Scale(4));
            var detail = file.Status is { } status ? $"{status}  ·  {item.Detail}" : item.Detail;
            if (item.Text is { } content && !string.IsNullOrWhiteSpace(item.Name))
            {
                var preview = content.AsSpan().TrimStart();
                var lineEnd = preview.IndexOfAny('\r', '\n');
                if (lineEnd >= 0) preview = preview[..lineEnd];
                if (!preview.IsEmpty) detail += "  ·  " + preview[..Math.Min(120, preview.Length)].ToString();
            }
            var lineHeight = Font.Height + (_detailFont?.Height ?? Font.Height);
            var top = bounds.Top + Math.Max(0, (bounds.Height - (detail.Length > 0 ? lineHeight : Font.Height)) / 2);
            const TextFormatFlags text = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(graphics, row.Text, Font, new Rectangle(imageRight, top, width, Font.Height), _colors.Text, text);
            if (detail.Length > 0)
                TextRenderer.DrawText(graphics, detail, _detailFont ?? Font,
                    new Rectangle(imageRight, top + Font.Height, width, _detailFont?.Height ?? Font.Height), _colors.Muted, text);
            var hot = row == _hotRow ? _hotAction : RowAction.None;
            if (item.Pinned || hot == RowAction.Pin)
                ShelfVisual.FillRounded(graphics, ShelfIcons.Center(pin, Scale(26)), Scale(6), _colors.PinnedSurface);
            var pinGlyph = item.Pinned && hot == RowAction.Pin ? ShelfGlyph.Unpin : ShelfGlyph.Pin;
            ShelfIcons.Draw(graphics, pinGlyph, ShelfIcons.Center(pin, Scale(16)),
                item.Pinned || hot == RowAction.Pin ? _colors.Accent : _colors.Control);
            if (hot == RowAction.Remove)
                ShelfVisual.FillRounded(graphics, ShelfIcons.Center(remove, Scale(26)), Scale(6), _colors.Surface);
            ShelfIcons.Draw(graphics, ShelfGlyph.Remove, ShelfIcons.Center(remove, Scale(15)),
                hot == RowAction.Remove ? _colors.Delete : _colors.Control);

            if (Focused && row.Focused)
            {
                using var focus = new Pen(_colors.Accent) { DashStyle = DashStyle.Dot };
                graphics.DrawRectangle(focus, bounds.X + 1, bounds.Y + 1, bounds.Width - 3, bounds.Height - 3);
            }
        }

        private void DrawLeading(Graphics graphics, Rectangle bounds, ShelfItem item, Bitmap? fileIcon)
        {
            var glyph = ShelfIcons.Kind(item);
            var colors = _colors.KindColors(glyph);
            ShelfVisual.FillRounded(graphics, bounds, Scale(7), colors.Fill);
            if (item.Png is { Length: > 0 } bytes && Thumbnail(item.Id, bytes) is { } thumbnail)
            {
                var ratio = Math.Min((double)bounds.Width / thumbnail.Width, (double)bounds.Height / thumbnail.Height);
                var width = Math.Max(1, (int)(thumbnail.Width * ratio));
                var height = Math.Max(1, (int)(thumbnail.Height * ratio));
                graphics.DrawImage(thumbnail, new Rectangle(bounds.X + (bounds.Width - width) / 2,
                    bounds.Y + (bounds.Height - height) / 2, width, height));
                return;
            }

            if (fileIcon is not null)
            {
                var iconSize = Scale(20);
                graphics.DrawImage(fileIcon, new Rectangle(bounds.X + (bounds.Width - iconSize) / 2, bounds.Y + (bounds.Height - iconSize) / 2, iconSize, iconSize));
                return;
            }

            ShelfIcons.Draw(graphics, glyph, ShelfIcons.Center(bounds, Scale(18)), colors.Ink);
        }

        private FileAppearance FileVisual(ShelfItem item)
        {
            if (item.Paths.Length == 0) return default;
            if (_fileAppearances.TryGetValue(item.Id, out var ready))
            {
                if (ReferenceEquals(ready.Paths, item.Paths)) return ready.Visual;
                ready.Visual.Icon?.Dispose();
                _fileAppearances.Remove(item.Id);
            }
            if (_fileAppearances.Count >= 80)
            {
                var oldest = _fileAppearances.Keys.First();
                _fileAppearances[oldest].Visual.Icon?.Dispose();
                _fileAppearances.Remove(oldest);
            }
            _fileAppearances[item.Id] = (item.Paths, default);
            _ = ResolveShellAppearance(item.Id, item.Paths);
            return default;
        }

        private async Task ResolveShellAppearance(Guid id, string[] paths)
        {
            bool Current() => !IsDisposed && _fileAppearances.TryGetValue(id, out var pending) &&
                ReferenceEquals(pending.Paths, paths);
            await _owner._shellLookups.WaitAsync();
            try
            {
                if (!Current()) return;
                var result = await Task.Run(() => GetFileAppearance(paths[0], paths.Length == 1));
                if (!Current())
                {
                    result.Icon?.Dispose();
                    return;
                }
                _fileAppearances[id].Visual.Icon?.Dispose();
                _fileAppearances[id] = (paths, result);
                Invalidate();
            }
            finally { _owner._shellLookups.Release(); }
        }

        private Bitmap? Thumbnail(Guid id, byte[] bytes)
        {
            if (_thumbnails.TryGetValue(id, out var cached))
            {
                if (ReferenceEquals(cached.Source, bytes)) return cached.Bitmap;
                cached.Bitmap.Dispose();
                _thumbnails.Remove(id);
            }
            try
            {
                using var stream = new MemoryStream(bytes, writable: false);
                using var source = Image.FromStream(stream);
                var ratio = Math.Min(1, 80.0 / Math.Max(source.Width, source.Height));
                var thumbnail = new Bitmap(Math.Max(1, (int)(source.Width * ratio)), Math.Max(1, (int)(source.Height * ratio)));
                using var graphics = Graphics.FromImage(thumbnail);
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.DrawImage(source, new Rectangle(Point.Empty, thumbnail.Size));
                _thumbnails.Add(id, (bytes, thumbnail));
                return thumbnail;
            }
            catch (ArgumentException) { return null; }
        }

        private void ShowPreview(ListViewItem row)
        {
            if (GestureActive || _owner.Busy || MouseButtons != MouseButtons.None ||
                row.Tag is not ShelfItem item || ReferenceEquals(_previewItem, item)) return;

            var pointer = PointToClient(Cursor.Position);
            if (HitAction(row, pointer) != RowAction.None) return;
            _previewItem = item;
            _previewText = item.Text ?? (item.Paths.Length > 0 ? string.Join(Environment.NewLine, item.Paths) : item.Title);
            if (_previewText.Length > 400) _previewText = _previewText[..400] + "…";

            var popup = PointToScreen(new Point(Math.Max(Scale(10), pointer.X - Scale(25)), row.Bounds.Bottom + Scale(4)));
            var area = Screen.FromPoint(popup).WorkingArea;
            if (popup.Y + Scale(110) > area.Bottom) popup.Y = PointToScreen(row.Bounds.Location).Y - Scale(114);
            popup.X = Math.Clamp(popup.X, area.Left, Math.Max(area.Left, area.Right - Scale(300)));
            popup.Y = Math.Max(area.Top, popup.Y);
            _previewTip.Show(_previewText, this, PointToClient(popup), 6500);
        }

        private void HidePreview()
        {
            _hoverTimer.Stop();
            _hoverRow = null;
            if (_previewItem is null) return;
            _previewItem = null;
            _previewTip.Hide(this);
        }

        private void DrawPreview(object? sender, DrawToolTipEventArgs e)
        {
            using var fill = new SolidBrush(_colors.Surface);
            using var edge = new Pen(_colors.Control);
            e.Graphics.FillRectangle(fill, e.Bounds);
            e.Graphics.DrawRectangle(edge, 0, 0, e.Bounds.Width - 1, e.Bounds.Height - 1);
            var body = Rectangle.Inflate(e.Bounds, -Scale(10), -Scale(10));
            if (_previewItem is { Png: { Length: > 0 } bytes } item && Thumbnail(item.Id, bytes) is { } image)
            {
                var scale = Math.Min(body.Height / (double)image.Height, Scale(100) / (double)image.Width);
                var preview = new Rectangle(body.X, body.Y, Math.Max(1, (int)(image.Width * scale)),
                    Math.Max(1, (int)(image.Height * scale)));
                e.Graphics.DrawImage(image, preview);
                body.Width -= preview.Width + Scale(10);
                body.X = preview.Right + Scale(10);
            }
            TextRenderer.DrawText(e.Graphics, _previewText, Font, body, _colors.Text,
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
        private ListViewItem? GetRow(Point point) => GetItemAt(Math.Min(Math.Max(1, Scale(12)), Math.Max(1, ClientSize.Width - 1)), point.Y);

        private void SelectForContextMenu(object? sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right || GetRow(e.Location) is not { } row) return;
            if (!row.Selected)
            {
                SelectedIndices.Clear();
                row.Selected = true;
            }
            row.Focused = true;
        }

        private void Press(Point at)
        {
            HidePreview();
            Focus();
            var row = GetRow(at);
            _pressedItem = row?.Tag as ShelfItem;
            var modifiers = ModifierKeys;
            var control = (modifiers & Keys.Control) != 0;
            var shift = (modifiers & Keys.Shift) != 0;
            _copyOnRelease = modifiers == Keys.None;

            _pressedAt = at;
            GestureActive = true;
            Capture = true;
            _pressedAction = HitAction(row, at);
            if (_pressedAction != RowAction.None) return;
            if (row is null)
            {
                _marqueeStart = control
                    ? SelectedItems.Cast<ListViewItem>().Select(selected => ((ShelfItem)selected.Tag!).Id).ToHashSet()
                    : [];
                if (!control)
                {
                    SelectedIndices.Clear();
                }
                return;
            }

            row.Focused = true;
            if (shift)
            {
                var anchor = Items.Cast<ListViewItem>().FirstOrDefault(candidate => ((ShelfItem)candidate.Tag!).Id == _anchor);
                if (!control)
                {
                    SelectedIndices.Clear();
                }
                var start = Math.Min(row.Index, anchor?.Index ?? row.Index);
                var end = Math.Max(row.Index, anchor?.Index ?? row.Index);
                for (var index = start; index <= end; index++) Items[index].Selected = true;
            }
            else if (control)
            {
                _toggleOffOnRelease = row.Selected;
                row.Selected = true;
                _anchor = _pressedItem?.Id;
            }
            else
            {
                _collapseOnRelease = row.Selected && _owner.Selection().Length > 1;
                if (!_collapseOnRelease) SelectOnly(row);
                _anchor = _pressedItem?.Id;
            }
        }

        private void SelectOnly(ListViewItem row)
        {
            SelectedIndices.Clear();
            row.Selected = true;
            row.Focused = true;
        }

        private void MovePointer(Point at)
        {
            if (_pressedAction != RowAction.None) return;
            var dragSize = SystemInformation.DragSize;
            if (_marqueeStart is null && (Math.Abs(at.X - _pressedAt.X) < dragSize.Width / 2
                && Math.Abs(at.Y - _pressedAt.Y) < dragSize.Height / 2)) return;
            if (_pressedItem is not null)
            {
                CancelGesture();
                _owner.StartOutgoingDrag();
                return;
            }
            if (_marqueeStart is null) return;

            _marquee = Rectangle.FromLTRB(Math.Min(at.X, _pressedAt.X), Math.Min(at.Y, _pressedAt.Y),
                Math.Max(at.X, _pressedAt.X) + 1, Math.Max(at.Y, _pressedAt.Y) + 1);
            foreach (ListViewItem row in Items)
                row.Selected = _marqueeStart.Contains(((ShelfItem)row.Tag!).Id) || _marquee.IntersectsWith(row.Bounds);
            Invalidate();
        }

        private void Release(Point at)
        {
            var released = ClientRectangle.Contains(at) ? GetRow(at) : null;
            var action = HitAction(released, at);
            bool same = _pressedItem is not null && ReferenceEquals(released?.Tag, _pressedItem);
            if (_pressedAction != RowAction.None)
            {
                var itemToChange = _pressedItem;
                bool commit = same && action == _pressedAction;
                CancelGesture();
                if (!commit || itemToChange is null) return;
                if (action == RowAction.Pin) _owner.TogglePins([itemToChange]);
                else _owner.Remove([itemToChange]);
                return;
            }
            bool copy = _copyOnRelease && ModifierKeys == Keys.None && same && action == RowAction.None;
            if ((_collapseOnRelease || _toggleOffOnRelease) && _pressedItem is { } item)
            {
                var row = Items.Cast<ListViewItem>().FirstOrDefault(candidate => ReferenceEquals(candidate.Tag, item));
                if (row is not null)
                {
                    if (_collapseOnRelease) SelectOnly(row);
                    else row.Selected = false;
                }
            }
            CancelGesture();
            if (copy) _owner.CopySelection();
        }

        internal bool CancelGesture()
        {
            if (!GestureActive) return false;
            GestureActive = false;
            _pressedItem = null;
            _copyOnRelease = false;
            _pressedAction = RowAction.None;
            _collapseOnRelease = false;
            _toggleOffOnRelease = false;
            _marqueeStart = null;
            _marquee = Rectangle.Empty;
            Capture = false;
            Invalidate();
            return true;
        }

        protected override void WndProc(ref Message message)
        {
            const int leftDown = 0x0201, leftUp = 0x0202, doubleClick = 0x0203, move = 0x0200, captureChanged = 0x0215, paint = 0x000F;
            var value = message.LParam.ToInt64();
            var point = new Point((short)(value & 0xffff), (short)((value >> 16) & 0xffff));
            switch (message.Msg)
            {
                case leftDown:
                    Press(point);
                    return;
                case leftUp when GestureActive:
                    Release(point);
                    return;
                case move when GestureActive:
                    MovePointer(point);
                    return;
                case doubleClick when GetRow(point) is { } row:
                    CancelGesture();
                    if (HitAction(row, point) == RowAction.None && row.Tag is ShelfItem item)
                        _owner.OpenItem(item);
                    return;
                case 0x007B when value != -1 && ModifierKeys == Keys.None: // WM_CONTEXTMENU for a mouse gesture.
                    var rowAtMenu = GetRow(PointToClient(point));
                    if (rowAtMenu?.Tag is ShelfItem edit)
                    {
                        HidePreview();
                        _owner.EditItem(edit);
                        return;
                    }
                    break;
                case 0x0115: // WM_VSCROLL
                case 0x020A: // WM_MOUSEWHEEL
                    HidePreview();
                    break;
                case captureChanged when GestureActive && !Capture:
                    CancelGesture();
                    break;
            }
            base.WndProc(ref message);
            if (message.Msg == paint && !_marquee.IsEmpty && IsHandleCreated)
            {
                using var graphics = Graphics.FromHwnd(Handle);
                using var outline = new Pen(_colors.Accent) { DashStyle = DashStyle.Dash };
                graphics.DrawRectangle(outline, _marquee);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SmallImageList = null;
                _rowSizes?.Dispose();
                _detailFont?.Dispose();
                ContextMenuStrip?.Dispose();
                _hoverTimer.Dispose();
                _previewTip.Dispose();
                foreach (var thumbnail in _thumbnails.Values) thumbnail.Bitmap.Dispose();
                foreach (var file in _fileAppearances.Values) file.Visual.Icon?.Dispose();
                _fileAppearances.Clear();
            }
            base.Dispose(disposing);
        }
    }
}
