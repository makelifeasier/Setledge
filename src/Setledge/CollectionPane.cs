using System.Runtime.InteropServices;

namespace Setledge;

internal sealed class CollectionPane : Panel
{
    private readonly ShelfStore _store;
    private readonly Func<ShelfItem[]> _shelfSelection;
    private readonly Func<ShelfItem[]?> _dragSource;
    private readonly Action<DataObject> _copy;
    private ShelfPalette _palette;
    private ImageList? _rowSizing;
    private readonly ShelfPicker _groups = new()
    {
        AccessibleName = "Collection", Name = "CollectionPicker", DropDownStyle = ComboBoxStyle.DropDownList,
        DisplayMember = nameof(ShelfCollection.Name), FlatStyle = FlatStyle.Flat, IntegralHeight = true
    };
    private readonly MemberList _items = new()
    {
        AccessibleName = "Collection items", Name = "CollectionItems", View = View.Details,
        HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, BorderStyle = BorderStyle.None
    };
    private readonly TextBox _preview = new()
    {
        AccessibleName = "Item preview", Name = "CollectionPreview", Multiline = true, ReadOnly = true,
        ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, Dock = DockStyle.Fill
    };
    private readonly PictureBox _picture = new()
    {
        AccessibleName = "Image preview", SizeMode = PictureBoxSizeMode.Zoom, TabStop = false, Visible = false, Dock = DockStyle.Fill
    };
    private readonly Panel _previewPanel = new();
    private readonly DropLabel _drop = new()
    {
        AccessibleName = "Drop into collection", Name = "CollectionDropArea",
        TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
    };
    private readonly Label _status = new()
    {
        AccessibleName = "Collection status", TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true
    };
    private bool _emptyHighlighted;
    private readonly ShelfActionButton _create;
    private readonly ShelfActionButton _rename;
    private readonly ShelfActionButton _deleteGroup;
    private readonly ShelfActionButton _pin;
    private readonly ShelfActionButton _addSelection;
    private readonly ShelfActionButton _up;
    private readonly ShelfActionButton _down;
    private readonly ShelfActionButton _remove;
    private readonly ShelfActionButton _undo;
    private (Guid Group, int Index, ShelfItem Item)? _removed;
    private readonly ShelfActionButton _files;
    private readonly ShelfActionButton _text;
    private readonly ToolTip _tips = new();
    private ShelfItem? _hoveredItem, _renderedItem, _hotRemove;
    private bool _refreshing, _modal;
    private bool _ready;
    internal string? CurrentName => CurrentGroup?.Name;
    internal bool Choosing => _groups.DroppedDown;
    internal bool Busy => _modal || Transferring || Choosing || _items.Capture;
    internal void FocusGroup()
    {
        if (CurrentGroup is null) _create.Focus();
        else _groups.Focus();
    }
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Transferring { get; private set; }

    internal CollectionPane(ShelfStore store, Func<ShelfItem[]> shelfSelection, Func<ShelfItem[]?> dragSource, Action<DataObject> copy)
    {
        _store = store;
        _shelfSelection = shelfSelection;
        _dragSource = dragSource;
        _copy = copy;
        _palette = ShelfPalette.From(store.Settings.Theme);
        Name = "CollectionPane";
        AccessibleName = "Collections";
        DoubleBuffered = true;
        ResizeRedraw = true;
        _create = Icon("New collection", ShelfGlyph.Add, () => EditName(false));
        _pin = Icon("Pin collection", ShelfGlyph.Pin, TogglePin);
        _rename = Icon("Rename", ShelfGlyph.Edit, () => EditName(true));
        _deleteGroup = Icon("Delete collection", ShelfGlyph.Clear, DeleteCollection);
        _up = Icon("Move up", ShelfGlyph.Up, () => MoveSelection(-1));
        _down = Icon("Move down", ShelfGlyph.Down, () => MoveSelection(1));
        _remove = Icon("Remove item", ShelfGlyph.Remove, RemoveSelection);
        _undo = Icon("Undo removal", ShelfGlyph.Undo, UndoRemoval);
        _addSelection = ActionButton("Add selection", () => AddItems(_shelfSelection()), ShelfButtonStyle.Accent);
        _addSelection.AccessibleName = "Add shelf selection";
        _files = TransferButton("Files", item => item.Paths.Length > 0);
        _text = TransferButton("Text", item => item.Text is not null);
        _previewPanel.Controls.AddRange([_preview, _picture]);
        _preview.Resize += (_, _) => UpdatePreviewScroll();
        Controls.AddRange([_groups, _create, _pin, _rename, _deleteGroup, _drop, _addSelection,
            _items, _previewPanel, _status, _files, _text, _up, _down, _remove, _undo]);
        _items.Columns.Add("Item");
        _items.OwnerDraw = true;
        _items.DrawItem += DrawRow;
        _items.DrawSubItem += (_, _) => { };
        _items.MouseMove += (_, e) =>
        {
            var row = _items.GetItemAt(e.X, e.Y);
            bool onRemove = row is not null && RemoveBounds(row.Bounds).Contains(e.Location);
            _items.Cursor = onRemove ? Cursors.Hand : Cursors.Default;
            var next = onRemove ? null : row?.Tag as ShelfItem;
            var remove = onRemove ? row?.Tag as ShelfItem : null;
            if (MouseButtons != MouseButtons.None || Transferring ||
                (ReferenceEquals(next, _hoveredItem) && ReferenceEquals(remove, _hotRemove))) return;
            _hotRemove = remove;
            _hoveredItem = next;
            RenderPreview(next ?? CurrentItem);
            _items.Invalidate();
        };
        _items.MouseLeave += (_, _) => ClearPreviewHover();
        _items.OwnerPane = this;
        _items.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F2 && CurrentItem is { } editing) { EditCollectionItem(editing); e.Handled = true; }
            if (e.KeyCode == Keys.Delete) { RemoveSelection(); e.Handled = true; }
            if (e.Control && e.KeyCode == Keys.C && CurrentItem is { } item) { Transfer([item], drag: false); e.Handled = true; }
            if (e.Alt && e.KeyCode is Keys.Up or Keys.Down) { MoveSelection(e.KeyCode == Keys.Up ? -1 : 1); e.Handled = true; }
        };

        _groups.SelectedIndexChanged += (_, _) =>
        {
            if (_refreshing) return;
            RefreshItems();
        };
        _items.AccessibleDescription = "Click to copy. Right-click or press F2 to edit. Hover to preview.";
        _items.SelectedIndexChanged += (_, _) => { if (!_refreshing) UpdateSelection(); };
        RegisterDrop(this);
        RegisterDrop(_drop);
        RegisterDrop(_preview);
        RegisterDrop(_previewPanel);
        RegisterDrop(_picture);
        RegisterDrop(_items);
        _store.CollectionsChanged += RefreshGroups;
        _ready = true;
        RefreshGroups();
    }

    private int Px(int logical) => ShelfPlacement.Pixels(logical, DeviceDpi);

    internal void ApplyAppearance(ShelfPalette palette, Font body, Font small, Font label)
    {
        _palette = palette;
        Font = body;
        BackColor = _items.BackColor = palette.Surface;
        ForeColor = _items.ForeColor = _preview.ForeColor = _groups.ForeColor = palette.Text;
        _previewPanel.BackColor = _preview.BackColor = _picture.BackColor = _groups.BackColor = palette.Well;
        _drop.BackColor = palette.PinnedSurface;
        _drop.ForeColor = palette.Accent;
        _status.ForeColor = palette.Muted;
        _create.Backdrop = CurrentGroup is null ? palette.Well : null;
        _groups.Font = label;
        _groups.Palette = palette;
        _groups.ItemHeight = Math.Max(label.Height + Px(6), Px(26));
        _preview.Font = _drop.Font = _status.Font = small;
        _previewPanel.Padding = new Padding(Px(10), Px(7), Px(10), Px(7));

        _drop.Padding = new Padding(Px(10), 0, Px(3), 0);
        foreach (var button in Controls.OfType<ShelfActionButton>())
        {
            button.Colors = palette;
            button.Font = small;
        }
        UpdateListRowHeight();
        PerformLayout();
        Invalidate(true);
    }

    protected override void OnLayout(LayoutEventArgs levent)
    {
        base.OnLayout(levent);
        if (!_ready || Width < Px(200) || Height < Px(170)) return;
        bool hasGroup = CurrentGroup is not null;
        int unit = Px(32);
        if (!hasGroup)
        {
            _create.SetBounds((Width - Px(158)) / 2, Height / 2 + Px(32), Px(158), Px(36));
            _status.SetBounds(0, Height - unit, Width, unit);
            return;
        }
        int top = Px(12);
        _groups.SetBounds(0, top + (unit - _groups.PreferredHeight) / 2, Width - 4 * unit - Px(6), _groups.PreferredHeight);
        _groups.DropDownWidth = Math.Max(_groups.Width, Math.Min(Width, Px(360)));
        _create.SetBounds(Width - 4 * unit, top, unit, unit);
        _pin.SetBounds(Width - 3 * unit, top, unit, unit);
        _rename.SetBounds(Width - 2 * unit, top, unit, unit);
        _deleteGroup.SetBounds(Width - unit, top, unit, unit);
        top += unit + Px(8);
        int addWidth = _addSelection.Visible ? Math.Min(Width / 2, Px(120)) : 0;
        _drop.SetBounds(0, top, Width - addWidth - (addWidth > 0 ? Px(6) : 0), unit);
        if (CurrentGroup is { } current)
        {
            string quantity = current.Items.Count == 1 ? "1 item" : $"{current.Items.Count} items";
            string label = $"{(current.Pinned ? "Pinned" : "Session")}  ·  {quantity}  ·  Drop here";
            _drop.Text = TextRenderer.MeasureText(label, _drop.Font).Width + _drop.Padding.Horizontal > _drop.Width
                ? $"{quantity}  ·  Drop here" : label;
        }
        _addSelection.SetBounds(Width - addWidth, top, addWidth, unit);
        top += unit + Px(6);
        int bottom = Height - Px(62);
        int room = Math.Max(unit, bottom - top);
        if (Width >= Px(490))
        {
            int split = Width * 3 / 5;
            _items.SetBounds(0, top, split - Px(8), room);
            _previewPanel.SetBounds(split, top, Width - split, room);
        }
        else
        {
            int preview = Math.Clamp(room / 4, Math.Max(Px(48), _preview.Font.Height * 2 + Px(15)), Px(130));
            _items.SetBounds(0, top, Width, Math.Max(unit, room - preview - Px(6)));
            _previewPanel.SetBounds(0, bottom - preview, Width, preview);
        }
        // Size the column after the native list has finished its resize. Doing this
        // inside SizeChanged can leave a stale horizontal scrollbar after shrinking.
        SizeColumns();
        _status.SetBounds(0, bottom, Width - (_undo.Visible ? unit : 0), Px(27));
        _undo.SetBounds(Width - unit, bottom, unit, Px(27));
        int actionsTop = Height - unit;
        int button = Math.Min(Px(88), (Width - 3 * unit - Px(12)) / 2);
        _files.SetBounds(0, actionsTop, button, unit);
        _text.SetBounds(button + Px(6), actionsTop, button, unit);
        _up.SetBounds(Width - 3 * unit, actionsTop, unit, unit);
        _down.SetBounds(Width - 2 * unit, actionsTop, unit, unit);
        _remove.SetBounds(Width - unit, actionsTop, unit, unit);
    }

    private ShelfActionButton Icon(string title, ShelfGlyph glyph, Action action) =>
        ShelfActionButton.IconButton(title, glyph, action, _tips);

    private ShelfCollection? CurrentGroup => _groups.SelectedItem as ShelfCollection;
    private ShelfItem? CurrentItem => _items.SelectedItems.Count == 1 ? _items.SelectedItems[0].Tag as ShelfItem : null;

    private ShelfActionButton ActionButton(string title, Action perform, ShelfButtonStyle style)
    {
        var button = new ShelfActionButton
        {
            Colors = _palette, Style = style, Text = title, AccessibleName = title, FlatStyle = FlatStyle.Flat
        };
        button.Click += (_, _) => perform();
        return button;
    }

    private ShelfActionButton TransferButton(string title, Func<ShelfItem, bool> filter)
    {
        Rectangle start = Rectangle.Empty;
        bool dragged = false;
        ShelfItem[] Items() => CurrentGroup?.Items.Where(filter).ToArray() ?? [];
        var button = ActionButton(title, () => { if (!dragged) Transfer(Items(), drag: false); }, ShelfButtonStyle.Accent);
        button.AccessibleName = $"Transfer all {title.ToLowerInvariant()}";
        _tips.SetToolTip(button, $"Drag to transfer all {title.ToLowerInvariant()}, or click to copy.");
        button.MouseDown += (_, e) =>
        {
            if (e.Button != MouseButtons.Left) return;
            Size threshold = SystemInformation.DragSize;
            start = new Rectangle(e.X - threshold.Width / 2, e.Y - threshold.Height / 2, threshold.Width, threshold.Height);
            dragged = false;
        };
        button.MouseMove += (_, e) =>
        {
            if (e.Button != MouseButtons.Left || start.IsEmpty || start.Contains(e.Location)) return;
            start = Rectangle.Empty;
            dragged = true;
            Transfer(Items(), drag: true);
            if (!IsDisposed) BeginInvoke(() => dragged = false);
        };
        return button;
    }

    private void RegisterDrop(Control target)
    {
        target.AllowDrop = true;
        target.DragEnter += Feedback;
        target.DragOver += Feedback;
        target.DragLeave += (_, _) => HighlightDrop(false);
        target.DragDrop += (_, e) =>
        {
            HighlightDrop(false);
            e.Effect = DragDropEffects.None;
            if (!CanDrop(e) || OleTransfer.Read(e.Data) is not { } item) return;
            if (AddItems(_dragSource() ?? [item])) e.Effect = DragDropEffects.Copy;
        };
    }

    private bool CanDrop(DragEventArgs e) => !Transferring &&
        (e.AllowedEffect & DragDropEffects.Copy) != 0 && OleTransfer.CanRead(e.Data);

    private void Feedback(object? sender, DragEventArgs e)
    {
        bool accepted = CanDrop(e);
        e.Effect = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        HighlightDrop(accepted);
    }

    private void HighlightDrop(bool accepted)
    {
        _drop.BackColor = accepted ? _palette.Selected : _palette.PinnedSurface;
        if (CurrentGroup is not null || _emptyHighlighted == accepted) return;
        _emptyHighlighted = accepted;
        _create.Backdrop = accepted ? _palette.Selected : _palette.Well;
        _create.Invalidate();
        Invalidate();
    }

    internal bool AddItems(IReadOnlyList<ShelfItem> items)
    {
        if (items.Count == 0)
        {
            Report("Select items in the shelf first.");
            return false;
        }
        // Only a completed drop may create the first group. It stays in memory until pinned.
        bool first = _store.Collections.Count == 0;
        var collection = first ? _store.CreateCollection("Collection 1") : CurrentGroup;
        if (collection is null) return false;
        _status.Text = "";
        int added = _store.AddToCollection(collection.Id, items);
        if (first && added == 0) _store.RemoveCollection(collection.Id);
        if (added == 0 && _status.Text.Length == 0) Report("No new items were added.");
        if (added > 0) Report(added == 1 ? "Added 1 item." : $"Added {added} items.");
        return added > 0;
    }

    private void RefreshGroups()
    {
        Guid? selected = CurrentGroup?.Id;
        _refreshing = true;
        try
        {
            _groups.Items.Clear();
            _groups.Items.AddRange(_store.Collections.Cast<object>().ToArray());
            int index = _store.Collections.ToList().FindIndex(group => group.Id == selected);
            if (_groups.Items.Count > 0) _groups.SelectedIndex = Math.Max(0, index);
        }
        finally { _refreshing = false; }
        RefreshItems();
    }

    private void RefreshItems()
    {
        var collection = CurrentGroup;
        var selected = CurrentItem?.Id;
        _hoveredItem = _hotRemove = null;
        _refreshing = true;
        _items.BeginUpdate();
        try
        {
            _items.Items.Clear();
            if (collection is not null)
            {
                _items.Items.AddRange(collection.Items.Select(item => new ListViewItem(item.Title) { Tag = item }).ToArray());
                foreach (ListViewItem row in _items.Items)
                    if (((ShelfItem)row.Tag!).Id == selected) { row.Selected = true; row.Focused = true; }
            }
        }
        finally
        {
            _items.EndUpdate();
            _refreshing = false;
        }

        SuspendLayout();
        bool hasGroup = collection is not null;
        foreach (Control control in Controls)
            control.Visible = hasGroup || control == _create;
        Invalidate();
        if (_removed is { } removed && !_store.Collections.Any(group => group.Id == removed.Group)) _removed = null;
        _undo.Visible = _removed is { } entry && collection?.Id == entry.Group;
        _create.Backdrop = hasGroup ? null : _palette.Well;
        _create.Glyph = hasGroup ? ShelfGlyph.Add : ShelfGlyph.None;
        _create.Style = hasGroup ? ShelfButtonStyle.Quiet : ShelfButtonStyle.Solid;
        _create.Invalidate();
        _pin.Active = collection?.Pinned == true;
        _pin.AccessibleName = _pin.Active ? "Unpin collection" : "Pin collection";
        _tips.SetToolTip(_pin, _pin.Active ? "Unpin collection" : "Pin collection to keep after restart");
        _pin.Invalidate();
        _status.Text = hasGroup ? "Drag a batch or click to copy" : "";
        if (collection is not null)
        {
            _groups.Invalidate();
            _tips.SetToolTip(_drop, $"Drop files, text or images into {collection.Name}");
            int fileCount = collection.Items.Count(item => item.Paths.Length > 0);
            int textCount = collection.Items.Count(item => item.Text is not null);
            _files.Caption = $"Files  {fileCount}";
            _text.Caption = $"Text  {textCount}";
            _files.Enabled = fileCount > 0;
            _text.Enabled = textCount > 0;
            _files.Invalidate();
            _text.Invalidate();
        }
        RefreshSelection();
        ResumeLayout(true);
        PerformLayout();
        SizeColumns();
        if (_items.SelectedIndices.Count > 0) _items.EnsureVisible(_items.SelectedIndices[0]);
        UpdateSelection();
    }

    internal void RefreshSelection()
    {
        int count = _shelfSelection().Length;
        _addSelection.Caption = count == 1 ? "Add 1 item" : $"Add {count} items";
        _addSelection.Visible = CurrentGroup is not null && count > 0;
        _addSelection.Invalidate();
    }

    internal void ChooseDestination()
    {
        if (CurrentGroup is null)
        {
            EditName(false);
            if (CurrentGroup is not null) AddItems(_shelfSelection());
            return;
        }
        _groups.Focus();
        if (_groups.Items.Count > 1) _groups.DroppedDown = true;
        Report("Choose a collection, then add the selection.");
    }

    private void UpdateSelection()
    {
        var group = CurrentGroup;
        var item = CurrentItem;
        int index = _items.SelectedIndices.Count == 1 ? _items.SelectedIndices[0] : -1;
        _up.Enabled = index > 0;
        _down.Enabled = index >= 0 && index + 1 < (group?.Items.Count ?? 0);
        _remove.Enabled = item is not null;

        RenderPreview(_hoveredItem ?? item);
    }

    private void ClearPreviewHover()
    {
        if (_hoveredItem is null && _hotRemove is null) return;
        _hoveredItem = _hotRemove = null;
        _items.Cursor = Cursors.Default;
        RenderPreview(CurrentItem);
        _items.Invalidate();
    }

    private void RenderPreview(ShelfItem? item)
    {
        if (ReferenceEquals(item, _renderedItem) && _preview.TextLength > 0) return;
        _renderedItem = item;
        _picture.Image?.Dispose();
        _picture.Image = null;
        _preview.Text = item switch
        {
            null => "Hover over or select an item to preview it.",
            { Png: not null } => "Image preview unavailable.",
            { Text: not null } => item.Text,
            _ => string.Join(Environment.NewLine, item.Paths)
        };
        if (item?.Png is { } png)
        {
            try
            {
                using var data = new MemoryStream(png, writable: false);
                using var image = Image.FromStream(data);
                int width = Math.Min(image.Width, 760);
                int height = Math.Max(1, (int)Math.Round((double)image.Height * width / image.Width));
                if (height > 520) { width = Math.Max(1, width * 520 / height); height = 520; }
                _picture.Image = new Bitmap(image, width, height);
            }
            catch (ArgumentException) { }
            catch (ExternalException) { }
        }
        _picture.Visible = _picture.Image is not null;
        _preview.Visible = _picture.Image is null;
        UpdatePreviewScroll();
    }

    private void UpdatePreviewScroll()
    {
        if (_preview.Width == 0 || _preview.Height == 0 || _picture.Image is not null) return;
        if (_preview.TextLength > 1024) { _preview.ScrollBars = ScrollBars.Vertical; return; }
        var height = TextRenderer.MeasureText(_preview.Text, _preview.Font,
            new Size(_preview.Width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix).Height;
        _preview.ScrollBars = height > _preview.Height ? ScrollBars.Vertical : ScrollBars.None;
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (!_ready) return;
        if (!Visible) ClearPreviewHover();
        else PerformLayout();
    }

    private void UpdateListRowHeight()
    {
        var previous = _rowSizing;
        int height = Math.Min(256, Math.Max(Font.Height + Px(10), Px(39)));
        _rowSizing = new ImageList { ImageSize = new Size(1, height) };
        using var blank = new Bitmap(1, height);
        _rowSizing.Images.Add(blank);
        _ = _rowSizing.Handle; // Materialize before the temporary bitmap is disposed, even on a hidden tab.
        _items.SmallImageList = _rowSizing;
        previous?.Dispose();
        SizeColumns();
    }

    private Rectangle RemoveBounds(Rectangle row) =>
        new(Math.Min(_items.ClientSize.Width, row.Right) - Px(34), row.Y, Px(32), row.Height);

    private void DrawRow(object? sender, DrawListViewItemEventArgs e)
    {
        if (e.Item.Tag is not ShelfItem item) return;
        var g = e.Graphics;
        var row = e.Bounds;
        using var brush = new SolidBrush(_palette.Surface);
        g.FillRectangle(brush, row);
        bool hot = item == _hotRemove;
        if (e.Item.Selected || item == _hoveredItem || hot)
            ShelfVisual.FillRounded(g, Rectangle.Inflate(row, 0, -1), Px(7), e.Item.Selected ? _palette.Selected : _palette.Hover);
        var glyph = ShelfIcons.Kind(item);
        var colors = _palette.KindColors(glyph);
        var tile = new Rectangle(Px(6), row.Top + (row.Height - Px(26)) / 2, Px(26), Px(26));
        ShelfVisual.FillRounded(g, tile, Px(6), colors.Fill);
        ShelfIcons.Draw(g, glyph, ShelfIcons.Center(tile, Px(16)), colors.Ink);
        var remove = RemoveBounds(row);
        var text = Rectangle.FromLTRB(tile.Right + Px(9), row.Top, remove.Left - Px(4), row.Bottom);
        TextRenderer.DrawText(g, e.Item.Text, _items.Font, text, _palette.Text, TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        if (hot) ShelfVisual.FillRounded(g, ShelfIcons.Center(remove, Px(26)), Px(6), _palette.Surface);
        ShelfIcons.Draw(g, ShelfGlyph.Remove, ShelfIcons.Center(remove, Px(15)), hot ? _palette.Delete : _palette.Control);
        if (_items.Focused && e.Item.Focused)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(row, -1, -1), _palette.Text, _palette.Surface);
    }

    private void SizeColumns()
    {
        if (_items.Columns.Count == 0) return;
        int rowHeight = (_rowSizing?.ImageSize.Height ?? Px(39)) + Px(4);
        int reserved = (long)_items.Items.Count * rowHeight > _items.Height ? SystemInformation.VerticalScrollBarWidth : 0;
        int width = Math.Max(1, Math.Min(_items.ClientSize.Width, _items.Width - reserved));
        if (_items.Columns[0].Width != width) _items.Columns[0].Width = width;
    }

    private bool Confirm(Form dialog)
    {
        _modal = true;
        try { return dialog.ShowDialog(FindForm()) == DialogResult.OK; }
        finally { _modal = false; }
    }

    private void EditCollectionItem(ShelfItem item)
    {
        if (CurrentGroup is not { } group) return;
        ClearPreviewHover();
        var edited = new ShelfItem
        {
            Id = item.Id, Name = item.Name, Text = item.Text, Paths = item.Paths, Png = item.Png,
            Tags = item.Tags, Group = item.Group, Pinned = item.Pinned, AddedAt = item.AddedAt
        };
        using var dialog = new ShelfItemEditor(edited, _palette, Font) { TopMost = FindForm()?.TopMost == true };
        if (!Confirm(dialog)) return;
        dialog.Apply(edited);
        if (_store.UpdateCollectionItem(group.Id, edited)) Report("Item updated.");
    }
    private void EditName(bool rename)
    {
        var existing = CurrentGroup;
        if (rename && existing is null) return;
        using var dialog = new CollectionNameDialog(_palette, Font, rename ? existing?.Name : null) { TopMost = FindForm()?.TopMost == true };
        if (!Confirm(dialog)) return;
        _status.Text = "";
        if (rename && existing is not null)
        {
            if (dialog.Value == existing.Name) return;
            if (!_store.RenameCollection(existing.Id, dialog.Value) && _status.Text.Length == 0)
                Report("Enter a unique collection name.");
            return;
        }
        var created = _store.CreateCollection(dialog.Value);
        if (created is null) Report("Enter a unique collection name.");
        else _groups.SelectedIndex = _store.Collections.Count - 1;
    }

    private void TogglePin()
    {
        if (CurrentGroup is not { } collection) return;
        _status.Text = "";
        if (_store.SetCollectionPinned(collection.Id, !collection.Pinned))
            Report(collection.Pinned ? "Collection will be kept for this session." : "Collection pinned.");
    }

    private void DeleteCollection()
    {
        if (CurrentGroup is not { } collection) return;
        if (collection.Items.Count > 0)
        {
            using var confirmation = new CollectionDeleteDialog(_palette, Font, collection) { TopMost = FindForm()?.TopMost == true };
            if (!Confirm(confirmation)) return;
        }
        if (_store.RemoveCollection(collection.Id)) Report("Collection deleted.");
    }

    private void RemoveSelection()
    {
        if (CurrentItem is { } item) RemoveItem(item);
    }

    private void RemoveItem(ShelfItem item)
    {
        if (CurrentGroup is not { } group) return;
        int index = group.Items.FindIndex(member => member.Id == item.Id);
        if (index < 0 || !_store.RemoveCollectionItem(group.Id, item.Id)) return;
        _removed = (group.Id, index, item);
        _undo.Visible = true;
        Report("Removed  ·  Ctrl+Z to undo");
    }

    internal void UndoRemoval()
    {
        if (_removed is not { } removed || CurrentGroup?.Id != removed.Group) return;
        if (!_store.RestoreCollectionItem(removed.Group, removed.Item, removed.Index))
        {
            if (CurrentGroup.ContainsMember(removed.Item))
            {
                _removed = null;
                _undo.Visible = false;
                Report("File is already in this collection.");
            }
            return;
        }
        _removed = null;
        _undo.Visible = false;
        var restored = _items.Items[Math.Min(removed.Index, _items.Items.Count - 1)];
        restored.Selected = true;
        restored.EnsureVisible();
        Report("Item restored.");
    }

    private void MoveSelection(int direction)
    {
        if (CurrentGroup is { } collection && CurrentItem is { } item)
            _store.MoveCollectionItem(collection.Id, item.Id, direction);
    }

    private void Transfer(IReadOnlyList<ShelfItem> items, bool drag)
    {
        if (OleTransfer.Write(items) is not { } data) return;
        try
        {
            if (drag)
            {
                Transferring = true;
                if (DoDragDrop(data, DragDropEffects.Copy) == DragDropEffects.Copy) Report("Transferred.");
            }
            else
            {
                _copy(data);
                Report("Copied to clipboard.");
            }
        }
        catch (ExternalException) { Report("Transfer unavailable. Try again."); }
        finally { Transferring = false; }
    }

    internal void Report(string message) => _status.Text = message;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _store.CollectionsChanged -= RefreshGroups;
            _items.SmallImageList = null;
            _picture.Image?.Dispose();
            _rowSizing?.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);

    }

    // Capture the row until release, just like the main lists. Windows can
    // otherwise run a nested list-view drag loop before delivering MouseUp.
    private sealed class MemberList : ListView
    {
        internal CollectionPane OwnerPane = null!;
        private ListViewItem? _pressed;
        private Point _start;
        private bool _remove;
        private bool _plain;

        internal MemberList() => DoubleBuffered = true;

        private void CancelPress()
        {
            _pressed = null;
            Capture = false;
        }

        protected override void WndProc(ref Message m)
        {
            const int Down = 0x0201, Up = 0x0202, DoubleClick = 0x0203, Move = 0x0200;
            const int CaptureChanged = 0x0215, RightUp = 0x0205, RightDown = 0x0204;
            var packed = m.LParam.ToInt64();
            var at = new Point((short)packed, (short)(packed >> 16));
            switch (m.Msg)
            {
                case Down:
                case RightDown:
                    Focus();
                    _pressed = GetItemAt(at.X, at.Y);
                    if (_pressed is null) { SelectedIndices.Clear(); return; }
                    _start = at;
                    _plain = ModifierKeys == Keys.None;
                    _remove = m.Msg == Down && OwnerPane.RemoveBounds(_pressed.Bounds).Contains(at);
                    if (!_remove)
                    {
                        _pressed.Focused = true;
                        _pressed.Selected = true;
                    }
                    Capture = true;
                    return;
                case Move when _pressed is { Tag: ShelfItem item }:
                    if (_remove || (m.WParam.ToInt64() & 1) == 0) return;
                    if (Math.Abs(at.X - _start.X) < Math.Max(1, SystemInformation.DragSize.Width / 2) &&
                        Math.Abs(at.Y - _start.Y) < Math.Max(1, SystemInformation.DragSize.Height / 2)) return;
                    CancelPress();
                    OwnerPane.ClearPreviewHover();
                    OwnerPane.Transfer([item], drag: true);
                    return;
                case Up:
                case RightUp:
                    var pressed = _pressed;
                    CancelPress();
                    if (pressed?.Tag is not ShelfItem row || !_plain || ModifierKeys != Keys.None ||
                        !ClientRectangle.Contains(at) || GetItemAt(at.X, at.Y) != pressed) return;
                    if (m.Msg == RightUp) OwnerPane.EditCollectionItem(row);
                    else if (OwnerPane.RemoveBounds(pressed.Bounds).Contains(at) == _remove)
                    {
                        if (_remove) OwnerPane.RemoveItem(row);
                        else OwnerPane.Transfer([row], drag: false);
                    }
                    return;
                case DoubleClick:
                    CancelPress();
                    return;
                case CaptureChanged when !Capture:
                    _pressed = null;
                    break;
            }
            base.WndProc(ref m);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (!_ready || CurrentGroup is not null) return;
        var g = e.Graphics;
        var zone = new Rectangle(0, Px(12), Width, Height - Px(12));
        ShelfVisual.FillRounded(g, zone, Px(10), _emptyHighlighted ? _palette.Selected : _palette.Well);
        int y = zone.Top + zone.Height / 2;
        int icon = Px(31);
        ShelfIcons.Draw(g, ShelfGlyph.Collect, new Rectangle((Width - icon) / 2, y - Px(79), icon, icon), _palette.Accent);
        var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
        TextRenderer.DrawText(g, "Drop here to start a collection", _groups.Font,
            new Rectangle(0, y - Px(38), Width, Px(25)), _palette.Text, flags);
        TextRenderer.DrawText(g, "Group files, text and images together.", _status.Font,
            new Rectangle(0, y - Px(13), Width, Px(24)), _palette.Muted, flags);
    }

    private sealed class DropLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? BackColor);
            ShelfVisual.FillRounded(e.Graphics, ClientRectangle, ShelfPlacement.Pixels(7, DeviceDpi), BackColor);
            var rect = Rectangle.FromLTRB(Padding.Left, 0, Width - Padding.Right, Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, rect, ForeColor, TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        }
    }

    private sealed class CollectionDeleteDialog : ShelfDialog
    {
        internal CollectionDeleteDialog(ShelfPalette palette, Font font, ShelfCollection collection) :
            base("Delete collection", "Delete", palette, new Size(390, 160), font)
        {
            AddFullWidth(new Label
            {
                Text = $"Remove “{collection.Name}” and its {collection.Items.Count} entries?\r\nYour original files stay where they are.",
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft
            }, height: 92);
        }
    }
    private sealed class CollectionNameDialog : ShelfDialog
    {
        private readonly TextBox _name;

        internal CollectionNameDialog(ShelfPalette palette, Font font, string? name) :
            base(name is null ? "New collection" : "Rename collection", name is null ? "Create" : "Save",
                palette, new Size(355, 130), font)
        {
            _name = new TextBox { MaxLength = 80, Text = name ?? "" };
            _name.TextChanged += (_, _) => ((Button)AcceptButton!).Enabled = !string.IsNullOrWhiteSpace(_name.Text);
            AddField("Name", _name);
            ((Button)AcceptButton!).Enabled = name is not null;
            Shown += (_, _) => { _name.Focus(); _name.SelectAll(); };
        }

        internal string Value => _name.Text.Trim();
    }
}
