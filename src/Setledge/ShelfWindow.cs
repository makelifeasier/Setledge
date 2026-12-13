using System.ComponentModel;
using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Setledge;

internal sealed partial class ShelfWindow : Form
{
    private readonly ShelfStore _store;
    private readonly ShelfList _shortcuts;
    private readonly ShelfList _temporary;
    private readonly TextBox _search = new() { AccessibleName = "Search shelf", PlaceholderText = "Files, text, tags…", BorderStyle = BorderStyle.None };
    private readonly Label _searchLabel = new() { AccessibleName = "Search", TabStop = false };
    private readonly Label _heading = new() { Text = "Setledge", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _status = new() { AccessibleName = "Shelf status", AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft };
    private readonly Panel _searchBox = new() { Dock = DockStyle.Fill };
    private readonly RowStyle _searchRow = new(SizeType.Absolute, 46);
    private readonly Button _collectionsButton;
    private readonly Button _stayOpen;
    private readonly Button _pin;
    private readonly Button _paste;
    private readonly Button _delete;
    private readonly Button _undo;
    private readonly Button _clear;
    private readonly SemaphoreSlim _shellLookups = new(2);
    private readonly ToolTip _tips = new();
    private ShelfPalette _palette;
    private CollectionWindow? _collections;
    private Font? _family;
    private Font? _headingFont;
    private bool _hasUndo;
    private int _modalDepth;
    private bool _refreshing;
    private bool _menuOpen;
    private string? _notice;

    internal event Action? SettingsChanged;
    internal event Action? HideRequested;
    internal bool Busy => _modalDepth != 0 || InternalDrag || _menuOpen || _collections?.Visible == true || _shortcuts.GestureActive || _temporary.GestureActive;
    internal bool WindowPinned { get; private set; }
    internal bool InternalDrag { get; private set; }
    internal bool CollectionDragActive => _collections?.Transferring == true;
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal nint PasteTarget { get; set; }

    protected override bool ShowWithoutActivation => true;

    internal ShelfWindow(ShelfStore store)
    {
        _store = store;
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
        Padding = new Padding(16, 12, 16, 8);
        DoubleBuffered = true;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(_searchRow);
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 41));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 59));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 27));
        Controls.Add(layout);

        var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var windowActions = ActionStrip();
        _stayOpen = ActionButton("Keep open", "Keep shelf open", ToggleWindowPin);
        windowActions.Controls.Add(_stayOpen);
        windowActions.Controls.Add(ActionButton("Settings", "Settings", EditSettings));
        windowActions.Controls.Add(ActionButton("Hide", "Hide shelf", RequestHide));
        header.Controls.Add(_heading, 0, 0);
        header.Controls.Add(windowActions, 1, 0);
        InitializeWindowChrome(header);
        layout.Controls.Add(header, 0, 0);

        _searchBox.Margin = new Padding(0, 5, 0, 6);
        _searchBox.Padding = new Padding(10, 0, 10, 0);
        _searchBox.Controls.Add(_search);
        _searchBox.Controls.Add(_searchLabel);
        _collectionsButton = ActionButton("Collections", "Open collections", ShowCollections, ShelfButtonStyle.Accent);
        _collectionsButton.AutoSize = false;
        _searchBox.Controls.Add(_collectionsButton);
        _collectionsButton.BringToFront();
        _searchLabel.Click += (_, _) => _search.Focus();
        _searchBox.Paint += (_, e) => ShelfVisual.FillRounded(e.Graphics, _searchBox.ClientRectangle,
            Math.Max(4, 10 * DeviceDpi / 96), _palette.Surface, _search.Focused ? _palette.Control : _palette.Divider);
        _searchLabel.Paint += (_, e) =>
        {
            int iconWidth = 18 * DeviceDpi / 96;
            var center = new Point(iconWidth / 2, _searchLabel.Height / 2);
            int radius = Math.Max(3, 4 * DeviceDpi / 96);
            using var pen = new Pen(_palette.Muted, Math.Max(1, 1.25f * DeviceDpi / 96));
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawEllipse(pen, center.X - radius, center.Y - radius, 2 * radius, 2 * radius);
            e.Graphics.DrawLine(pen, center.X + radius - 1, center.Y + radius - 1,
                center.X + radius + 4, center.Y + radius + 4);
            int textX = iconWidth + 4 * DeviceDpi / 96;
            TextRenderer.DrawText(e.Graphics, "Search", _searchLabel.Font,
                new Rectangle(textX, 0, Math.Max(1, _searchLabel.Width - textX), _searchLabel.Height), _palette.Muted,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        };
        _searchBox.Resize += (_, _) => PlaceSearch();
        _searchBox.Click += (_, _) => _search.Focus();
        _search.GotFocus += (_, _) => _searchBox.Invalidate();
        _search.LostFocus += (_, _) => _searchBox.Invalidate();
        _search.TextChanged += (_, _) => { _notice = null; RefreshItems(); };
        layout.Controls.Add(_searchBox, 0, 1);

        var actions = ActionStrip();
        actions.Margin = new Padding(0, 0, 0, 9);
        _pin = ActionButton("Pin", "Pin or unpin selected items", ToggleItemPins);
        _paste = ActionButton("Paste", "Paste selected items", PasteSelection);
        _delete = ActionButton("Delete", "Delete selected", () => Remove(Selection()));
        _undo = ActionButton("Undo", "Undo delete", Undo);
        _clear = ActionButton("Clear", "Clear temporary shelf", ClearTemporary);
        _tips.SetToolTip(_clear, "Clear the temporary shelf");
        _tips.SetToolTip(_paste, "Paste into the last active app (Ctrl+Enter)");
        _tips.SetToolTip(_undo, "Undo the most recent delete (Ctrl+Z)");
        actions.Controls.AddRange([_pin, _paste, _delete, _undo, _clear]);
        layout.Controls.Add(actions, 0, 2);

        _shortcuts = new ShelfList(this, "Shortcuts", "Drop items here to keep them.", true);
        _temporary = new ShelfList(this, "Temporary shelf", "Drop files, text, or images here.", false);
        layout.Controls.Add(_shortcuts.SectionPanel, 0, 3);
        layout.Controls.Add(_temporary.SectionPanel, 0, 4);
        layout.Controls.Add(_status, 0, 5);
        ApplyAppearance();
        RefreshItems();
    }

    internal void ShowCollections()
    {
        if (_collections is { IsDisposed: false } existing)
        {
            existing.Activate();
            return;
        }
        var collections = new CollectionWindow(_store, Selection) { TopMost = TopMost };
        _collections = collections;
        collections.PositionBeside(this);
        collections.Shown += (_, _) => collections.PositionBeside(this);
        collections.Show(this);
    }

    private static FlowLayoutPanel ActionStrip() => new()
    {
        AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink,
        FlowDirection = FlowDirection.LeftToRight,
        Margin = Padding.Empty,
        WrapContents = false,
        Dock = DockStyle.Fill
    };

    private static Button ActionButton(string text, string name, Action action, ShelfButtonStyle style = ShelfButtonStyle.Quiet)
    {
        var button = new ShelfActionButton
        {
            Text = text,
            AccessibleName = name,
            Style = style,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            MinimumSize = new Size(40, 30),
            Padding = new Padding(4, 0, 4, 0),
            Margin = new Padding(0, 0, 5, 0),
            UseVisualStyleBackColor = false,
            FlatStyle = FlatStyle.Flat
        };
        button.Click += (_, _) => action();
        return button;
    }

    private void PlaceSearch()
    {
        var inset = _searchBox.Padding.Left;
        var labelWidth = TextRenderer.MeasureText("Search", _searchLabel.Font).Width + 24 * DeviceDpi / 96;
        var left = inset + labelWidth + 6 * DeviceDpi / 96;
        _searchLabel.SetBounds(inset, 2, labelWidth, Math.Max(1, _searchBox.Height - 4));
        var buttonSize = _collectionsButton.GetPreferredSize(Size.Empty);
        var buttonInset = Math.Max(3, DeviceDpi * 3 / 96);
        var buttonLeft = Math.Max(0, _searchBox.Width - buttonSize.Width - buttonInset);
        var buttonHeight = Math.Max(1, Math.Min(buttonSize.Height, _searchBox.Height - 2 * buttonInset));
        _collectionsButton.SetBounds(buttonLeft, Math.Max(0, (_searchBox.Height - buttonHeight) / 2), buttonSize.Width, buttonHeight);
        _search.SetBounds(left, Math.Max(2, (_searchBox.Height - _search.PreferredHeight) / 2),
            Math.Max(1, buttonLeft - left - inset), _search.PreferredHeight);
    }

    private void ApplyAppearance()
    {
        var oldFamily = _family;
        var oldHeading = _headingFont;
        _palette = ShelfPalette.From(_store.Settings.Theme);
        _family = ShelfPalette.CreateFont(_store.Settings.FontFamily, Math.Clamp(_store.Settings.FontSize, 8, 20));
        _headingFont = ShelfPalette.CreateFont(_family.Name, Math.Max(16, _family.Size + 3), FontStyle.Bold);
        Font = _family;
        _heading.Font = _headingFont;
        SuspendLayout();
        LayoutAppearance(this);
        _shortcuts.ApplyAppearance(_palette, _family);
        _temporary.ApplyAppearance(_palette, _family);
        _searchBox.BackColor = _palette.Surface;
        _search.BackColor = _palette.Surface;
        _searchLabel.BackColor = _palette.Surface;
        _searchLabel.ForeColor = _palette.Muted;
        _status.ForeColor = _palette.Muted;
        int buttonInset = Math.Max(3, DeviceDpi * 3 / 96);
        int buttonHeight = Math.Max(_collectionsButton.GetPreferredSize(Size.Empty).Height, _collectionsButton.MinimumSize.Height);
        _searchRow.Height = Math.Max(46, buttonHeight + _searchBox.Margin.Vertical + 2 * buttonInset);
        PlaceSearch();
        ResumeLayout(true);
        oldFamily?.Dispose();
        oldHeading?.Dispose();
    }

    private void LayoutAppearance(Control parent)
    {
        parent.BackColor = _palette.Window;
        parent.ForeColor = _palette.Text;
        if (parent is Button button)
        {
            button.BackColor = _palette.Surface;
            button.FlatAppearance.BorderColor = _palette.Control;
            button.FlatAppearance.MouseOverBackColor = _palette.Hover;
            button.FlatAppearance.MouseDownBackColor = _palette.Selected;
            if (button is ShelfActionButton shelfButton) shelfButton.Colors = _palette;
        }
        foreach (Control control in parent.Controls) LayoutAppearance(control);
    }

    internal void RefreshItems()
    {
        if (IsDisposed) return;
        var selected = Selection().Select(item => item.Id).ToHashSet();
        var query = _search.Text.Trim();
        var matches = _store.Items.Where(item => SearchMatch(item, query)).ToArray();
        _refreshing = true;
        try
        {
            _shortcuts.SetItems(matches.Where(item => item.Pinned), selected, query.Length != 0);
            _temporary.SetItems(matches.Where(item => !item.Pinned), selected, query.Length != 0);
        }
        finally { _refreshing = false; }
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
    }

    private ShelfItem[] Selection() => _shortcuts.SelectedItems.Cast<ListViewItem>()
        .Concat(_temporary.SelectedItems.Cast<ListViewItem>()).Select(row => (ShelfItem)row.Tag!).ToArray();

    internal void SelectAllVisible()
    {
        _refreshing = true;
        try
        {
            _shortcuts.BeginUpdate();
            _temporary.BeginUpdate();
            foreach (ListViewItem row in _shortcuts.Items) row.Selected = true;
            foreach (ListViewItem row in _temporary.Items) row.Selected = true;
        }
        finally
        {
            _temporary.EndUpdate();
            _shortcuts.EndUpdate();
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

    private void UpdateSelection()
    {
        var selected = Selection();
        _delete.Enabled = selected.Length > 0;
        _pin.Enabled = selected.Length > 0;
        _pin.Text = selected.Length > 0 && selected.All(item => item.Pinned) ? "Unpin" : "Pin";
        _paste.Enabled = selected.Length > 0;
        _undo.Enabled = _hasUndo;
        _clear.Enabled = _store.Items.Any(item => !item.Pinned);
        _status.Text = _notice ?? (selected.Length == 0
            ? $"{_shortcuts.Items.Count} pinned  ·  {_temporary.Items.Count} temporary"
            : $"{selected.Length} selected");
    }

    private void ClearOtherSelection(ShelfList list)
    {
        var other = list == _shortcuts ? _temporary : _shortcuts;
        other.SelectedIndices.Clear();
    }

    private void ToggleWindowPin()
    {
        WindowPinned = !WindowPinned;
        _stayOpen.Text = WindowPinned ? "Unstick" : "Keep open";
        _stayOpen.AccessibleName = WindowPinned ? "Allow shelf to auto-hide" : "Keep shelf open";
        Notify(WindowPinned ? "Shelf stays open." : "Auto-hide is on.");
    }

    private void RequestHide()
    {
        WindowPinned = false;
        _stayOpen.Text = "Keep open";
        _stayOpen.AccessibleName = "Keep shelf open";
        HideRequested?.Invoke();
    }

    internal void AddPaths(bool folder)
    {
        _modalDepth++;
        try
        {
            if (folder)
            {
                using var choose = new FolderBrowserDialog { Description = "Choose a folder to add to Shortcuts", UseDescriptionForTitle = true };
                if (choose.ShowDialog(this) == DialogResult.OK)
                    _store.Add(new ShelfItem { Paths = [choose.SelectedPath] }, pinned: true);
                return;
            }
            using var files = new OpenFileDialog { Title = "Choose files to add to Shortcuts", Multiselect = true, CheckFileExists = true, RestoreDirectory = true };
            if (files.ShowDialog(this) == DialogResult.OK)
                _store.Add(new ShelfItem { Paths = files.FileNames }, pinned: true);
        }
        finally { _modalDepth--; }
    }

    private void ShowAddMenu(Control button)
    {
        var menu = new ContextMenuStrip { BackColor = _palette.Surface, ForeColor = _palette.Text, ShowImageMargin = false };
        menu.Renderer = new ToolStripProfessionalRenderer(new ShelfMenuColors(_palette));
        menu.Items.Add("Add files…", null, (_, _) => AddPaths(false));
        menu.Items.Add("Add folder…", null, (_, _) => AddPaths(true));
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => { _menuOpen = false; BeginInvoke(menu.Dispose); };
        menu.Show(button, new Point(0, button.Height));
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
        var selected = Selection();
        var pin = selected.Any(item => !item.Pinned);
        _store.SetPinned(selected, pin);
        if (selected.Length > 0) Notify(pin ? "Pinned to Shortcuts." : "Moved to the temporary shelf.");
    }

    private void Remove(IReadOnlyList<ShelfItem> items)
    {
        if (items.Count == 0) return;
        _hasUndo = true;
        _store.Remove(items);
        Notify(items.Count == 1 ? "Removed from shelf. Undo is available." : $"Removed {items.Count} items. Undo is available.");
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
        if (PasteTarget == 0 || PasteTarget == Handle)
        {
            Notify("Open the destination app before pasting.");
            return;
        }
        if (OleTransfer.Paste(PasteTarget, selected))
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
            Clipboard.SetDataObject(data, true, 3, 30);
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
        finally { InternalDrag = false; }
    }

    private bool CanAccept(DragEventArgs args) =>
        !InternalDrag && (args.AllowedEffect & DragDropEffects.Copy) != 0 && OleTransfer.CanRead(args.Data);

    private void ReceiveDrop(bool pinned, DragEventArgs args)
    {
        args.Effect = DragDropEffects.None;
        if (!CanAccept(args) || OleTransfer.Read(args.Data) is not { } item) return;
        var previousCount = _store.Items.Count;
        _store.Add(item, pinned);
        if (_store.Items.Count == previousCount)
        {
            Notify(pinned ? "Already in Shortcuts." : "No items were added.");
            return;
        }
        args.Effect = DragDropEffects.Copy;
        Notify(pinned ? "Added to Shortcuts." : "Added to the temporary shelf.");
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
            Add(item.Pinned ? "Unpin" : "Pin to Shortcuts", ToggleItemPins);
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
        if (keyData == (Keys.Control | Keys.F))
        {
            _search.Focus();
            _search.SelectAll();
            return true;
        }
        if (keyData == Keys.Escape)
        {
            if (_shortcuts.CancelGesture() || _temporary.CancelGesture()) return true;
            if (_search.TextLength > 0) _search.Clear();
            else RequestHide();
            return true;
        }
        if (keyData == (Keys.Control | Keys.Enter))
        {
            PasteSelection();
            return true;
        }
        if (!_search.Focused)
        {
            var current = (_shortcuts.Focused ? _shortcuts.CurrentItem : _temporary.CurrentItem)
                ?? Selection().FirstOrDefault();
            switch (keyData)
            {
                case Keys.Delete: Remove(Selection()); return true;
                case Keys.Control | Keys.Z: Undo(); return true;
                case Keys.Control | Keys.C: CopySelection(); return true;
                case Keys.Control | Keys.A:
                    SelectAllVisible();
                    return true;
                case Keys.Enter when current is not null && (_shortcuts.Focused || _temporary.Focused):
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
            MessageBox.Show(this, $"Setledge {version}\n\nAn edge shelf for files, images, and text.\n\nCtrl+Shift+Y  Show shelf\nCtrl+F  Search\nCtrl+Enter  Paste selected items\nAlt+Up / Alt+Down  Reorder\nF2  Edit selected item\nDelete / Ctrl+Z  Remove / undo",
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
        private readonly bool _pinned;
        private readonly string _title;
        private readonly string _emptyHint;
        private readonly Panel _panel;
        private readonly Panel _sectionHeader;
        private readonly Label _heading;
        private readonly Label _empty;
        private readonly ColumnHeader _column;
        private readonly ToolTip _previewTip = new() { OwnerDraw = true, ShowAlways = true };
        private readonly System.Windows.Forms.Timer _hoverTimer = new() { Interval = 425 };
        private ListViewItem? _hoverRow;
        private ShelfItem? _previewItem;
        private string _previewText = "";
        private readonly Dictionary<Guid, (byte[] Source, Bitmap Bitmap)> _thumbnails = [];
        private readonly Dictionary<Guid, FileAppearance> _fileAppearances = [];
        private ShelfPalette _colors;
        private Font? _detailFont;
        private Font? _sectionFont;
        private ImageList? _rowSizes;
        private ShelfItem? _pressedItem;
        private HashSet<Guid>? _marqueeStart;
        private Point _pressedAt;
        private Rectangle _marquee;
        private Guid? _anchor;
        private bool _copyOnRelease;
        private bool _collapseOnRelease;
        private bool _toggleOffOnRelease;
        private bool _dropActive;

        internal Control SectionPanel { get; }
        internal bool GestureActive { get; private set; }
        internal ShelfItem? CurrentItem => FocusedItem?.Selected == true
            ? FocusedItem.Tag as ShelfItem
            : SelectedItems.Count > 0 ? SelectedItems[0].Tag as ShelfItem : null;

        internal ShelfList(ShelfWindow owner, string title, string emptyHint, bool pinned)
        {
            _owner = owner;
            _title = title;
            _emptyHint = emptyHint;
            _pinned = pinned;
            Name = pinned ? "ShortcutsList" : "TemporaryShelfList";
            AccessibleName = title;
            AccessibleDescription = "Click to copy. Right-click or press F2 to edit. Shift+right-click for more actions.";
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
            _column = Columns.Add(title);
            DrawItem += (_, e) => DrawRow(e.Graphics, e.Bounds, e.Item);
            DrawSubItem += (_, _) => { };
            DrawColumnHeader += (_, _) => { };
            ItemSelectionChanged += (_, _) => owner.SelectionChanged();
            MouseDown += SelectForContextMenu;
            MouseMove += (_, e) =>
            {
                var row = GetRow(e.Location);
                if (row is not null && RowAction(row.Bounds).Contains(e.Location)) row = null;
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
            MouseLeave += (_, _) => HidePreview();
            VisibleChanged += (_, _) => { if (!Visible) HidePreview(); };
            _previewTip.Popup += (_, e) => e.ToolTipSize = new Size(Scale(300), Scale(110));
            _previewTip.Draw += DrawPreview;
            ContextMenuStrip = owner.MakeMenu(this);

            _panel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0, 0, 0, 12) };
            _sectionHeader = new Panel { Dock = DockStyle.Top };
            _heading = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft, AccessibleName = title + " section" };
            _sectionHeader.Controls.Add(_heading);
            if (pinned)
            {
                Button? add = null;
                add = ActionButton("Add…", "Add files or folder to Shortcuts", () => owner.ShowAddMenu(add!));
                add.Dock = DockStyle.Right;
                _sectionHeader.Controls.Add(add);
            }
            _empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, Text = emptyHint };
            _panel.Controls.Add(this);
            _panel.Controls.Add(_empty);
            _panel.Controls.Add(_sectionHeader);
            _sectionHeader.SendToBack();
            SectionPanel = _panel;
            foreach (var zone in new Control[] { _panel, _sectionHeader, _heading, _empty, this })
            {
                zone.AllowDrop = true;
                zone.DragEnter += DragOverZone;
                zone.DragOver += DragOverZone;
                zone.DragLeave += (_, _) => HighlightZone(false);
                zone.DragDrop += (_, e) =>
                {
                    HighlightZone(false);
                    owner.ReceiveDrop(pinned, e);
                };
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
            _panel.BackColor = active ? _colors.Accent : _colors.Window;
            _sectionHeader.BackColor = _heading.BackColor = active ? _colors.PinnedSurface : _colors.Window;
        }

        internal void ApplyAppearance(ShelfPalette colors, Font font)
        {
            _colors = colors;
            BackColor = _empty.BackColor = colors.Surface;
            ForeColor = _heading.ForeColor = colors.Text;
            _empty.ForeColor = colors.Muted;
            _panel.BackColor = colors.Window;
            _sectionHeader.BackColor = _heading.BackColor = colors.Window;
            _heading.Padding = new Padding(Scale(8), 0, Scale(8), 0);
            _sectionHeader.Height = Math.Max(Scale(34), Font.Height + Scale(14));
            var previous = _detailFont;
            var previousHeading = _sectionFont;
            _detailFont = ShelfPalette.CreateFont(font.Name, Math.Max(8, font.Size - 1.5f));
            _sectionFont = ShelfPalette.CreateFont(font.Name, font.Size, FontStyle.Bold);
            _heading.Font = _sectionFont;
            previous?.Dispose();
            previousHeading?.Dispose();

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
                _fileAppearances[id].Icon?.Dispose();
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
                _heading.Text = $"{_title}   ·   {newItems.Length}";
                _empty.Text = filtered ? "No matching items." : _emptyHint;
                _empty.Visible = newItems.Length == 0;
                Visible = newItems.Length > 0;
                ResizeColumn();
            }
            finally { EndUpdate(); }
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ResizeColumn();
        }

        private void ResizeColumn()
        {
            if (_column is null) return;
            var reserved = Items.Count * (_rowSizes?.ImageSize.Height ?? Scale(48)) > ClientSize.Height
                ? SystemInformation.VerticalScrollBarWidth : 0;
            var width = Math.Max(1, Width - reserved);
            if (_column.Width != width) _column.Width = width;
        }

        private int Scale(int logical) => logical * DeviceDpi / 96;
        private Rectangle RowAction(Rectangle bounds)
        {
            var width = Math.Max(Scale(60), TextRenderer.MeasureText("Delete", _detailFont ?? Font).Width + Scale(8));
            return new Rectangle(bounds.Right - width - Scale(2), bounds.Y + Scale(5), width, Math.Max(1, bounds.Height - Scale(10)));
        }

        private void DrawRow(Graphics graphics, Rectangle bounds, ListViewItem row)
        {
            if (row.Tag is not ShelfItem item || bounds.Width < Scale(44)) return;
            bounds.Width = Math.Min(bounds.Width, ClientSize.Width);
            using var back = new SolidBrush(_colors.Surface);
            graphics.FillRectangle(back, bounds);
            if (row.Selected)
                ShelfVisual.FillRounded(graphics, Rectangle.Inflate(bounds, -Scale(3), -Scale(2)), Scale(6), _colors.Selected);
            var leading = new Rectangle(bounds.Left + Scale(10), bounds.Y + (bounds.Height - Scale(30)) / 2, Scale(30), Scale(30));
            var file = FileVisual(item);
            DrawLeading(graphics, leading, item, file.Icon);
            var action = RowAction(bounds);
            var imageRight = leading.Right + Scale(9);
            var width = Math.Max(1, action.Left - imageRight - Scale(4));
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
            TextRenderer.DrawText(graphics, "Delete", _detailFont ?? Font, action, _colors.Delete,
                text | TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter);

            if (Focused && row.Focused)
            {
                using var focus = new Pen(_colors.Accent) { DashStyle = DashStyle.Dot };
                graphics.DrawRectangle(focus, bounds.X + 1, bounds.Y + 1, bounds.Width - 3, bounds.Height - 3);
            }
        }

        private void DrawLeading(Graphics graphics, Rectangle bounds, ShelfItem item, Bitmap? fileIcon)
        {
            ShelfVisual.FillRounded(graphics, bounds, Scale(7), _colors.PinnedSurface);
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

            var center = new Point(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
            var size = Scale(15);
            var icon = new Rectangle(center.X - size / 2, center.Y - size / 2, size, size);
            using var pen = new Pen(_colors.Accent, Math.Max(1, Scale(1)));
            if (item.Paths.Length > 1)
            {
                graphics.DrawRectangle(pen, icon.X + Scale(3), icon.Y, icon.Width - Scale(3), icon.Height - Scale(4));
                graphics.DrawRectangle(pen, icon.X, icon.Y + Scale(4), icon.Width - Scale(3), icon.Height - Scale(3));
            }
            else if (item.Paths.Length == 1)
            {
                graphics.DrawRectangle(pen, icon.X + Scale(2), icon.Y, icon.Width - Scale(4), icon.Height);
                graphics.DrawLine(pen, icon.X + Scale(5), center.Y, icon.Right - Scale(5), center.Y);
                graphics.DrawLine(pen, icon.X + Scale(5), center.Y + Scale(3), icon.Right - Scale(5), center.Y + Scale(3));
            }
            else
            {
                graphics.DrawLine(pen, icon.Left, icon.Top + Scale(3), icon.Right, icon.Top + Scale(3));
                graphics.DrawLine(pen, center.X, icon.Top + Scale(3), center.X, icon.Bottom - Scale(1));
                graphics.DrawLine(pen, center.X - Scale(3), icon.Bottom - Scale(1), center.X + Scale(3), icon.Bottom - Scale(1));
            }
        }

        private FileAppearance FileVisual(ShelfItem item)
        {
            if (item.Paths.Length == 0) return default;
            if (_fileAppearances.TryGetValue(item.Id, out var ready)) return ready;
            if (_fileAppearances.Count >= 80)
            {
                var oldest = _fileAppearances.Keys.First();
                _fileAppearances[oldest].Icon?.Dispose();
                _fileAppearances.Remove(oldest);
            }
            _fileAppearances[item.Id] = default;
            _ = ResolveShellAppearance(item.Id, item.Paths[0], item.Paths.Length == 1);
            return default;
        }

        private async Task ResolveShellAppearance(Guid id, string path, bool useIcon)
        {
            await _owner._shellLookups.WaitAsync();
            try
            {
                if (IsDisposed || !_fileAppearances.ContainsKey(id)) return;
                var result = await Task.Run(() => GetFileAppearance(path, useIcon));
                if (IsDisposed || !_fileAppearances.ContainsKey(id))
                {
                    result.Icon?.Dispose();
                    return;
                }
                _fileAppearances[id].Icon?.Dispose();
                _fileAppearances[id] = result;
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
            if (RowAction(row.Bounds).Contains(pointer)) return;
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
                _owner.ClearOtherSelection(this);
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

            if (row is not null && RowAction(row.Bounds).Contains(at))
            {
                _owner.Remove([(ShelfItem)row.Tag!]);
                _pressedItem = null;
                return;
            }

            _pressedAt = at;
            GestureActive = true;
            Capture = true;
            if (row is null)
            {
                _marqueeStart = control
                    ? SelectedItems.Cast<ListViewItem>().Select(selected => ((ShelfItem)selected.Tag!).Id).ToHashSet()
                    : [];
                if (!control)
                {
                    _owner.ClearOtherSelection(this);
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
                    _owner.ClearOtherSelection(this);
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
            _owner.ClearOtherSelection(this);
            SelectedIndices.Clear();
            row.Selected = true;
            row.Focused = true;
        }

        private void MovePointer(Point at)
        {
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
            bool copy = _copyOnRelease && ModifierKeys == Keys.None && ClientRectangle.Contains(at)
                && _pressedItem is not null && ReferenceEquals(GetRow(at)?.Tag, _pressedItem);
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
                    if (!RowAction(row.Bounds).Contains(point) && row.Tag is ShelfItem item)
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
                _sectionFont?.Dispose();
                ContextMenuStrip?.Dispose();
                _hoverTimer.Dispose();
                _previewTip.Dispose();
                foreach (var thumbnail in _thumbnails.Values) thumbnail.Bitmap.Dispose();
                foreach (var file in _fileAppearances.Values) file.Icon?.Dispose();
                _fileAppearances.Clear();
            }
            base.Dispose(disposing);
        }
    }
}
