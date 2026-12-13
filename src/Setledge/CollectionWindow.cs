using System.Runtime.InteropServices;

namespace Setledge;

internal sealed class CollectionWindow : Form
{
    private readonly ShelfStore _store;
    private readonly Func<ShelfItem[]> _shelfSelection;
    private readonly ShelfPalette _palette;
    private readonly Font _bodyFont;
    private readonly Font _sectionFont;
    private ImageList? _rowSizing;
    private readonly ComboBox _groups = new()
    {
        AccessibleName = "Collection", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill,
        DisplayMember = nameof(ShelfCollection.Name), Margin = new Padding(0, 3, 8, 3)
    };
    private readonly ListView _items = new()
    {
        AccessibleName = "Collection items", Name = "CollectionItems", View = View.Details,
        HeaderStyle = ColumnHeaderStyle.Nonclickable, FullRowSelect = true, MultiSelect = false,
        HideSelection = false, Dock = DockStyle.Fill, Margin = Padding.Empty, BorderStyle = BorderStyle.None
    };
    private readonly TextBox _preview = new()
    {
        AccessibleName = "Item preview", Name = "CollectionPreview", Dock = DockStyle.Fill,
        Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None
    };
    private readonly PictureBox _picture = new()
    {
        AccessibleName = "Image preview", SizeMode = PictureBoxSizeMode.Zoom, Dock = DockStyle.Fill,
        TabStop = false, Visible = false
    };
    private readonly Label _drop = new()
    {
        AccessibleName = "Drop into collection", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
        Padding = new Padding(12, 0, 0, 0), Margin = new Padding(0, 0, 0, 10)
    };
    private readonly Label _status = new()
    {
        AccessibleName = "Collection status", Dock = DockStyle.Fill, AutoEllipsis = true,
        TextAlign = ContentAlignment.MiddleLeft, Margin = Padding.Empty
    };
    private readonly Button _rename;
    private readonly Button _deleteGroup;
    private readonly Button _pin;
    private readonly Button _addSelection;
    private readonly Button _up;
    private readonly Button _down;
    private readonly Button _remove;
    private readonly Button _files;
    private readonly Button _text;
    private readonly ToolTip _tips = new();
    private ShelfItem? _hoveredItem, _copyCandidate, _renderedItem;
    private Point _pressedAt;
    private bool _refreshing;
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal bool Transferring { get; private set; }

    internal CollectionWindow(ShelfStore store, Func<ShelfItem[]> shelfSelection)
    {
        _store = store;
        _shelfSelection = shelfSelection;
        _palette = ShelfPalette.From(store.Settings.Theme);
        _bodyFont = ShelfPalette.CreateFont(store.Settings.FontFamily, store.Settings.FontSize);
        _sectionFont = ShelfPalette.CreateFont(_bodyFont.Name, _bodyFont.Size, FontStyle.Bold);
        Font = _bodyFont;
        Text = "Setledge Collections";
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        MinimizeBox = false;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(556, 500);
        MinimumSize = new Size(480, 390);
        Padding = new Padding(20, 14, 20, 10);
        BackColor = _palette.Window;
        ForeColor = _palette.Text;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        Controls.Add(layout);

        var picker = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Margin = Padding.Empty
        };
        picker.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        picker.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        picker.Controls.Add(_groups, 0, 0);
        picker.Controls.Add(ActionButton("New collection", () => EditName(false), ShelfButtonStyle.Solid), 1, 0);
        layout.Controls.Add(picker, 0, 0);

        _pin = ActionButton("Pin collection", TogglePin);
        _rename = ActionButton("Rename", () => EditName(true));
        _deleteGroup = ActionButton("Delete collection", DeleteCollection);
        layout.Controls.Add(ActionBar(_pin, _rename, _deleteGroup), 0, 1);
        _tips.SetToolTip(_pin, "A pinned collection returns after you restart Setledge.");

        _drop.BackColor = _palette.PinnedSurface;
        _drop.ForeColor = _palette.Text;
        layout.Controls.Add(_drop, 0, 2);
        _items.BackColor = _preview.BackColor = _groups.BackColor = _palette.Surface;
        _items.ForeColor = _preview.ForeColor = _groups.ForeColor = _palette.Text;
        _items.Columns.Add("Item");
        _items.Columns.Add("Type");
        _items.SizeChanged += (_, _) => SizeColumns();
        _items.OwnerDraw = !SystemInformation.HighContrast;
        _items.DrawColumnHeader += DrawCollectionHeader;
        _items.DrawSubItem += DrawCollectionCell;
        _status.ForeColor = _palette.Muted;

        _up = ActionButton("Move up", () => MoveSelection(-1));
        _down = ActionButton("Move down", () => MoveSelection(1));
        _remove = ActionButton("Remove item", RemoveSelection);
        _addSelection = ActionButton("Add shelf selection", () => AddItems(_shelfSelection()));
        layout.Controls.Add(ActionBar(_up, _down, _remove, _addSelection), 0, 4);

        var previewPanel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(8, 0, 0, 0), Padding = new Padding(12, 4, 12, 8), BackColor = _palette.Surface };
        var previewBody = new Panel { Dock = DockStyle.Fill, BackColor = _palette.Surface };
        previewBody.Controls.Add(_preview);
        previewBody.Controls.Add(_picture);
        previewPanel.Controls.Add(previewBody);
        var previewTitle = new Label
        {
            Text = "Preview", Dock = DockStyle.Top, Height = 34, TextAlign = ContentAlignment.MiddleLeft,
            Font = _sectionFont, ForeColor = _palette.Muted
        };
        previewPanel.Controls.Add(previewTitle);

        var workspace = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64));
        workspace.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        workspace.RowStyles.Add(new RowStyle(SizeType.Percent, 0));
        workspace.Controls.Add(_items, 0, 0);
        workspace.Controls.Add(previewPanel, 1, 0);
        layout.Controls.Add(workspace, 0, 3);
        workspace.Resize += (_, _) =>
        {
            bool stacked = workspace.Width < 480 * DeviceDpi / 96;
            var next = stacked ? new TableLayoutPanelCellPosition(0, 1) : new TableLayoutPanelCellPosition(1, 0);
            if (workspace.GetCellPosition(previewPanel).Equals(next)) return;
            workspace.SuspendLayout();
            workspace.SetCellPosition(previewPanel, next);
            workspace.ColumnStyles[0].Width = stacked ? 100 : 64;
            workspace.ColumnStyles[1].Width = stacked ? 0 : 36;
            workspace.RowStyles[0].Height = stacked ? 68 : 100;
            workspace.RowStyles[1].Height = stacked ? 32 : 0;
            previewPanel.Margin = stacked ? new Padding(0, 8, 0, 0) : new Padding(8, 0, 0, 0);
            workspace.ResumeLayout(true);
        };

        _files = TransferButton("Files", item => item.Paths.Length > 0);
        _text = TransferButton("Text", item => item.Text is not null);
        var transferLabel = new Label
        {
            Text = "Drag to send · click to copy", AutoSize = true, ForeColor = _palette.Muted,
            Margin = new Padding(0, 8, 8, 0)
        };
        layout.Controls.Add(ActionBar(transferLabel, _files, _text), 0, 5);
        layout.Controls.Add(_status, 0, 6);

        _groups.SelectedIndexChanged += (_, _) =>
        {
            if (_refreshing) return;
            _status.Text = "";
            RefreshItems();
        };
        _items.AccessibleDescription = "Click to copy. Right-click or press F2 to edit. Hover over an item to preview.";
        _items.SelectedIndexChanged += (_, _) => { if (!_refreshing) UpdateSelection(); };
        _items.ItemMouseHover += (_, e) =>
        {
            if (MouseButtons != MouseButtons.None || Transferring || e.Item?.Tag is not ShelfItem item) return;
            _hoveredItem = item;
            RenderPreview(item);
        };
        _items.MouseMove += (_, e) =>
        {
            if (_hoveredItem is not null && !ReferenceEquals(_items.GetItemAt(e.X, e.Y)?.Tag, _hoveredItem))
                ClearPreviewHover();
        };
        _items.MouseLeave += (_, _) => ClearPreviewHover();
        _items.MouseDown += (_, e) =>
        {
            _pressedAt = e.Location;
            _copyCandidate = e.Button == MouseButtons.Left && ModifierKeys == Keys.None
                ? _items.GetItemAt(e.X, e.Y)?.Tag as ShelfItem : null;
        };
        _items.MouseUp += (_, e) =>
        {
            var candidate = _copyCandidate;
            _copyCandidate = null;
            if (_items.GetItemAt(e.X, e.Y)?.Tag is not ShelfItem item) return;
            if (e.Button == MouseButtons.Right && ModifierKeys == Keys.None)
                EditCollectionItem(item);
            else if (e.Button == MouseButtons.Left && ModifierKeys == Keys.None && ReferenceEquals(candidate, item)
                && Math.Abs(e.X - _pressedAt.X) < Math.Max(1, SystemInformation.DragSize.Width / 2)
                && Math.Abs(e.Y - _pressedAt.Y) < Math.Max(1, SystemInformation.DragSize.Height / 2))
                Transfer([item], drag: false);
        };
        _items.ItemDrag += (_, e) =>
        {
            if (e.Button == MouseButtons.Left && e.Item is ListViewItem { Tag: ShelfItem item })
            {
                _copyCandidate = null;
                ClearPreviewHover();
                Transfer([item], drag: true);
            }
        };
        _items.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.F2 && CurrentItem is { } editing) { EditCollectionItem(editing); e.Handled = true; }
            if (e.KeyCode == Keys.Delete) { RemoveSelection(); e.Handled = true; }
            if (e.Control && e.KeyCode == Keys.C && CurrentItem is { } item) { Transfer([item], drag: false); e.Handled = true; }
            if (e.Alt && e.KeyCode is Keys.Up or Keys.Down) { MoveSelection(e.KeyCode == Keys.Up ? -1 : 1); e.Handled = true; }
        };

        RegisterDrop(_drop);
        RegisterDrop(_items);
        _store.CollectionsChanged += RefreshGroups;
        _store.SaveFailed += Report;
        RefreshGroups();
    }

    internal void PositionBeside(Form shelf)
    {
        var area = Screen.FromControl(shelf).WorkingArea;
        var shelfBounds = shelf.Bounds;
        if (!IsHandleCreated)
        {
            int dpi = shelf.DeviceDpi;
            ClientSize = new Size(Math.Min(556 * dpi / 96, area.Width - 32), Math.Min(500 * dpi / 96, area.Height - 60));
            MinimumSize = new Size(Math.Min(480 * dpi / 96, area.Width), Math.Min(390 * dpi / 96, area.Height));
        }
        if (Height > area.Height) Height = area.Height;
        int x = shelfBounds.Left - area.Left >= area.Right - shelfBounds.Right
            ? shelfBounds.Left - Width - 8
            : shelfBounds.Right + 8;
        Location = new Point(Math.Clamp(x, area.Left, Math.Max(area.Left, area.Right - Width)),
            Math.Clamp(shelfBounds.Top, area.Top, Math.Max(area.Top, area.Bottom - Height)));
    }

    private ShelfCollection? CurrentGroup => _groups.SelectedItem as ShelfCollection;
    private ShelfItem? CurrentItem => _items.SelectedItems.Count == 1 ? _items.SelectedItems[0].Tag as ShelfItem : null;

    private static FlowLayoutPanel ActionBar(params Control[] controls)
    {
        var panel = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 3, 0, 3) };
        panel.Controls.AddRange(controls);
        return panel;
    }

    private Button ActionButton(string title, Action perform, ShelfButtonStyle style = ShelfButtonStyle.Quiet)
    {
        var button = new ShelfActionButton
        {
            Colors = _palette, Style = style, Text = title, AutoSize = true, MinimumSize = new Size(48, 32),
            Padding = new Padding(8, 0, 8, 0), Margin = new Padding(0, 0, 6, 3), FlatStyle = FlatStyle.Flat,
            UseVisualStyleBackColor = false, BackColor = _palette.Window, ForeColor = _palette.Text
        };
        button.Click += (_, _) => perform();
        return button;
    }

    private Button TransferButton(string title, Func<ShelfItem, bool> filter)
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
        target.DragLeave += (_, _) => _drop.BackColor = _palette.PinnedSurface;
        target.DragDrop += (_, e) =>
        {
            _drop.BackColor = _palette.PinnedSurface;
            e.Effect = DragDropEffects.None;
            if (!CanDrop(e) || OleTransfer.Read(e.Data) is not { } item) return;
            if (AddItems([item])) e.Effect = DragDropEffects.Copy;
        };
    }

    private bool CanDrop(DragEventArgs e) => !Transferring && CurrentGroup is not null &&
        (e.AllowedEffect & DragDropEffects.Copy) != 0 && OleTransfer.CanRead(e.Data);

    private void Feedback(object? sender, DragEventArgs e)
    {
        bool accepted = CanDrop(e);
        e.Effect = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        _drop.BackColor = accepted ? _palette.Selected : _palette.PinnedSurface;
    }

    private bool AddItems(IReadOnlyList<ShelfItem> items)
    {
        var collection = CurrentGroup;
        if (collection is null) return false;
        if (items.Count == 0)
        {
            Report("Select items in the shelf first.");
            return false;
        }
        _status.Text = "";
        int added = _store.AddToCollection(collection.Id, items);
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
        _hoveredItem = null;
        _refreshing = true;
        _items.BeginUpdate();
        try
        {
            _items.Items.Clear();
            if (collection is not null)
            {
                _items.Items.AddRange(collection.Items.Select(item => new ListViewItem(
                    [item.Title, item.Paths.Length > 0 ? "File" : item.Png is not null ? "Image" : "Text"]) { Tag = item }).ToArray());
                foreach (ListViewItem row in _items.Items)
                    if (((ShelfItem)row.Tag!).Id == selected) { row.Selected = true; row.Focused = true; }
            }
        }
        finally
        {
            _items.EndUpdate();
            _refreshing = false;
        }

        _pin.Enabled = _rename.Enabled = _deleteGroup.Enabled = _addSelection.Enabled = collection is not null;
        _pin.Text = collection?.Pinned == true ? "Unpin collection" : "Pin collection";
        _drop.Text = collection is null ? "Create a collection to start adding items." :
            collection.Pinned ? "Drop files, text, or images · Saved after restart" : "Drop files, text, or images · This session";
        if (collection is not null) _drop.Text += $" · {collection.Items.Count} items";
        _files.Enabled = collection?.Items.Any(item => item.Paths.Length > 0) == true;
        _text.Enabled = collection?.Items.Any(item => item.Text is not null) == true;
        UpdateSelection();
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
        if (_hoveredItem is null) return;
        _hoveredItem = null;
        RenderPreview(CurrentItem);
    }

    private void RenderPreview(ShelfItem? item)
    {
        if (item is not null && ReferenceEquals(item, _renderedItem)) return;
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
        _preview.Visible = !_picture.Visible;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ShelfVisual.ApplyTitleBar(Handle, _palette);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        UpdateListRowHeight();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        UpdateListRowHeight();
    }

    private void UpdateListRowHeight()
    {
        var previous = _rowSizing;
        int height = Math.Min(256, Math.Max(Font.Height + 8, 32 * DeviceDpi / 96));
        _rowSizing = new ImageList { ImageSize = new Size(1, height) };
        using var blank = new Bitmap(1, height);
        _rowSizing.Images.Add(blank);
        _items.SmallImageList = _rowSizing;
        previous?.Dispose();
        SizeColumns();
    }

    private void DrawCollectionHeader(object? sender, DrawListViewColumnHeaderEventArgs e)
    {
        using var fill = new SolidBrush(_palette.Window);
        e.Graphics.FillRectangle(fill, e.Bounds);
        TextRenderer.DrawText(e.Graphics, e.Header?.Text ?? "", _sectionFont, CollectionCell(e.Bounds), _palette.Muted, CellTextStyle);
    }

    private void DrawCollectionCell(object? sender, DrawListViewSubItemEventArgs e)
    {
        var selected = e.Item?.Selected == true;
        using var fill = new SolidBrush(selected ? _palette.Selected : _palette.Surface);
        e.Graphics.FillRectangle(fill, e.Bounds);
        var foreground = e.ColumnIndex == 0 ? _palette.Text : _palette.Muted;
        TextRenderer.DrawText(e.Graphics, e.SubItem?.Text ?? "", Font, CollectionCell(e.Bounds), foreground, CellTextStyle);
        if (e.ColumnIndex == 0 && _items.Focused && e.Item?.Focused == true)
        {
            using var focus = new Pen(_palette.Control) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dot };
            e.Graphics.DrawRectangle(focus, Rectangle.Inflate(e.Bounds, -1, -1));
        }
    }

    private Rectangle CollectionCell(Rectangle bounds)
    {
        int padding = 8 * DeviceDpi / 96;
        bounds.X += padding;
        bounds.Width = Math.Max(1, bounds.Width - 2 * padding);
        return bounds;
    }

    private const TextFormatFlags CellTextStyle = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

    private void SizeColumns()
    {
        if (_items.Columns.Count != 2) return;
        int typeWidth = 85 * DeviceDpi / 96;
        _items.Columns[1].Width = typeWidth;
        _items.Columns[0].Width = Math.Max(32, _items.ClientSize.Width - typeWidth - SystemInformation.VerticalScrollBarWidth);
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
        using var dialog = new ShelfItemEditor(edited, _palette, Font) { TopMost = TopMost };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        dialog.Apply(edited);
        if (_store.UpdateCollectionItem(group.Id, edited)) Report("Item updated.");
    }
    private void EditName(bool rename)
    {
        var existing = CurrentGroup;
        if (rename && existing is null) return;
        using var dialog = new CollectionNameDialog(_palette, Font, rename ? existing?.Name : null) { TopMost = TopMost };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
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
            using var confirmation = new CollectionDeleteDialog(_palette, Font, collection) { TopMost = TopMost };
            if (confirmation.ShowDialog(this) != DialogResult.OK) return;
        }
        if (_store.RemoveCollection(collection.Id)) Report("Collection deleted.");
    }

    private void RemoveSelection()
    {
        if (CurrentGroup is { } collection && CurrentItem is { } item &&
            _store.RemoveCollectionItem(collection.Id, item.Id)) Report("Item removed.");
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
                Clipboard.SetDataObject(data, copy: true, retryTimes: 5, retryDelay: 30);
                Report("Copied to clipboard.");
            }
        }
        catch (ExternalException) { Report("Transfer unavailable. Try again."); }
        finally { Transferring = false; }
    }

    private void Report(string message) => _status.Text = message;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _store.CollectionsChanged -= RefreshGroups;
            _store.SaveFailed -= Report;
            _picture.Image?.Dispose();
            _rowSizing?.Dispose();
            _tips.Dispose();
        }
        base.Dispose(disposing);
        if (disposing)
        {
            _sectionFont.Dispose();
            _bodyFont.Dispose();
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
