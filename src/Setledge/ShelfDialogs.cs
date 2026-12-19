using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Setledge;

internal readonly record struct ShelfPalette(
    Color Window, Color Surface, Color PinnedSurface, Color Text, Color Muted,
    Color Divider, Color Control, Color Accent, Color Selected, Color Hover, Color Delete)
{
    internal static ShelfPalette From(string theme)
    {
        if (SystemInformation.HighContrast)
            return new(SystemColors.Control, SystemColors.Window, SystemColors.Control, SystemColors.WindowText,
                SystemColors.WindowText, SystemColors.WindowText, SystemColors.WindowText, SystemColors.HotTrack,
                SystemColors.Control, SystemColors.ControlLight, SystemColors.WindowText);

        var dark = theme == "Dark";
        if (theme is not ("Dark" or "Light"))
        {
            try
            {
                dark = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
                    "AppsUseLightTheme", 1) is 0;
            }
            catch (System.Security.SecurityException) { }
            catch (UnauthorizedAccessException) { }
        }
        return dark
            ? new(Rgb(0x181B20), Rgb(0x181B20), Rgb(0x242D31), Rgb(0xF2F5FA), Rgb(0xA9B6C5),
                Rgb(0x30363F), Rgb(0x8192A6), Rgb(0x65DFCA), Rgb(0x1D4441), Rgb(0x252B34), Rgb(0xFF9A9F))
            : new(Rgb(0xFFFFFF), Rgb(0xFFFFFF), Rgb(0xE5F5F1), Rgb(0x192636), Rgb(0x58677A),
                Rgb(0xE4E9F0), Rgb(0x758397), Rgb(0x006E62), Rgb(0xD6F2EC), Rgb(0xF1F5F9), Rgb(0xB32F42));
    }

    internal Color Well => SystemInformation.HighContrast ? Window :
        Window.GetBrightness() < .5f ? Rgb(0x22262D) : Rgb(0xF4F6F9);

    internal (Color Ink, Color Fill) KindColors(ShelfGlyph kind)
    {
        if (SystemInformation.HighContrast) return (Text, Surface);
        bool dark = Window.GetBrightness() < .5f;
        return kind switch
        {
            ShelfGlyph.Text => dark ? (Rgb(0xB9B6FF), Rgb(0x322F4B)) : (Rgb(0x6650AF), Rgb(0xF0EDFC)),
            ShelfGlyph.Stack => dark ? (Rgb(0xF2CA83), Rgb(0x403329)) : (Rgb(0x9A5B0A), Rgb(0xFFF3DB)),
            _ => (Accent, PinnedSurface)
        };
    }

    internal Color AccentText => Accent.GetBrightness() > .55f ? Rgb(0x172722) : Color.White;

    internal static Font CreateFont(string name, float size, FontStyle style = FontStyle.Regular)
    {
        try { return new Font(name, size, style); }
        catch (ArgumentException) { return new Font(SystemFonts.MessageBoxFont!.Name, size, style); }
    }

    private static Color Rgb(int rgb) => Color.FromArgb(255, (rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
}

internal static class ShelfVisual
{
    internal static void ApplyTitleBar(nint handle, ShelfPalette palette)
    {
        if (palette.Window.GetBrightness() >= 0.4f || SystemInformation.HighContrast) return;
        var dark = 1;
        _ = DwmSetWindowAttribute(handle, 20, ref dark, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, uint attribute, ref int value, int valueSize);

    internal static void FillRounded(Graphics graphics, Rectangle bounds, int radius, Color fill, Color? border = null)
    {
        if (bounds.Width < 2 || bounds.Height < 2) return;
        var diameter = Math.Clamp(radius * 2, 1, Math.Min(bounds.Width, bounds.Height) - 1);
        using var path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter - 1, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter - 1, bounds.Bottom - diameter - 1, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter - 1, diameter, diameter, 90, 90);
        path.CloseFigure();

        var previous = graphics.SmoothingMode;
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var brush = new SolidBrush(fill);
        graphics.FillPath(brush, path);
        if (border is { } outline)
        {
            using var pen = new Pen(outline);
            graphics.DrawPath(pen, path);
        }
        graphics.SmoothingMode = previous;
    }
}

internal enum ShelfButtonStyle { Quiet, Accent, Solid, Tab }

internal sealed class ShelfActionButton : Button
{
    internal ShelfPalette Colors;
    internal ShelfButtonStyle Style;
    internal ShelfGlyph Glyph;
    internal bool Active;
    internal bool DropTarget;
    internal string? Caption;
    internal Font? CountFont;
    internal Color? Backdrop;

    internal static ShelfActionButton IconButton(string name, ShelfGlyph glyph, Action action, ToolTip tips, string? hint = null)
    {
        var button = new ShelfActionButton
        {
            AccessibleName = name, Text = name, Glyph = glyph, Margin = Padding.Empty,
            Size = new Size(32, 32), FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false
        };
        tips.SetToolTip(button, hint ?? name);
        button.Click += (_, _) => action();
        return button;
    }
    private bool _hovered;
    private bool _pressed;

    protected override void OnMouseEnter(EventArgs e)
    {
        base.OnMouseEnter(e);
        _hovered = true;
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hovered = false;
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        _pressed = true;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _pressed = false;
        Invalidate();
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        base.OnMouseCaptureChanged(e);
        _pressed = false;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int Px(int value) => ShelfPlacement.Pixels(value, DeviceDpi);
        var background = Backdrop ?? Parent?.BackColor ?? Colors.Window;
        e.Graphics.Clear(background);
        bool solid = Style == ShelfButtonStyle.Solid;
        bool tab = Style == ShelfButtonStyle.Tab;
        var fill = !Enabled ? background
            : DropTarget || _pressed ? Colors.Selected
            : solid && !_hovered ? Colors.Accent
            : _hovered ? Colors.Hover
            : Style == ShelfButtonStyle.Accent || (Active && !tab) ? Colors.PinnedSurface : background;
        var text = !Enabled ? SystemInformation.HighContrast ? SystemColors.GrayText : Color.FromArgb(
                (Colors.Muted.R + background.R) / 2, (Colors.Muted.G + background.G) / 2, (Colors.Muted.B + background.B) / 2)
            : solid && !_hovered && !_pressed ? Colors.AccentText
            : Active || DropTarget || Style == ShelfButtonStyle.Accent ? Colors.Accent
            : _hovered && Glyph is ShelfGlyph.Clear or ShelfGlyph.Remove ? Colors.Delete
            : _hovered || Glyph == ShelfGlyph.None && !tab ? Colors.Text : Colors.Muted;
        Color? border = Focused && ShowFocusCues || DropTarget ? Colors.Accent : null;
        var bounds = Rectangle.Inflate(ClientRectangle, -1, -1);
        if (fill != background || border is not null)
            ShelfVisual.FillRounded(e.Graphics, bounds, Px(7), fill, border);
        if (Glyph != ShelfGlyph.None)
        {
            ShelfIcons.Draw(e.Graphics, Glyph, ShelfIcons.Center(ClientRectangle, Px(18)), text);
            return;
        }
        if (tab)
        {
            const TextFormatFlags flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int labelWidth = TextRenderer.MeasureText(e.Graphics, Text, Font, Size.Empty, flags).Width;
            int left = Px(5);
            TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(left, 0, labelWidth + 2, Height), text, flags);
            int countWidth = Math.Max(Px(20), TextRenderer.MeasureText(e.Graphics, Caption, CountFont, Size.Empty, flags).Width + Px(10));
            int h = Px(20);
            var counter = new Rectangle(left + labelWidth + Px(8), (Height - h) / 2, countWidth, h);
            if (counter.Right <= Width)
            {
                ShelfVisual.FillRounded(e.Graphics, counter, h / 2, Active ? Colors.PinnedSurface : Colors.Well);
                TextRenderer.DrawText(e.Graphics, Caption, CountFont, counter, text, flags | TextFormatFlags.HorizontalCenter);
            }
            if (Active)
            {
                using var line = new SolidBrush(Colors.Accent);
                e.Graphics.FillRectangle(line, left, Height - Px(2), Math.Min(Width, counter.Right) - left, Px(2));
            }
            return;
        }
        var caption = Caption ?? Text;
        TextRenderer.DrawText(e.Graphics, caption, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
            TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
    }
}

internal sealed class ShelfMenuColors(ShelfPalette palette) : ProfessionalColorTable
{
    public override Color ToolStripDropDownBackground => palette.Surface;
    public override Color MenuItemBorder => palette.Control;
    public override Color MenuBorder => palette.Control;
    public override Color MenuItemSelected => palette.Selected;
    public override Color MenuItemSelectedGradientBegin => palette.Selected;
    public override Color MenuItemSelectedGradientEnd => palette.Selected;
    public override Color SeparatorDark => palette.Divider;
    public override Color SeparatorLight => palette.Divider;
}

internal abstract class ShelfDialog : Form
{
    protected TableLayoutPanel Fields { get; }
    protected ShelfPalette Palette { get; }

    protected ShelfDialog(string title, string submit, ShelfPalette palette, Size clientSize, Font? font = null)
    {
        Palette = palette;
        Text = title;
        ClientSize = clientSize;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Font = font ?? SystemFonts.MessageBoxFont;
        Padding = new Padding(20);
        BackColor = palette.Window;
        ForeColor = palette.Text;
        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        Fields = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 0, Margin = Padding.Empty, AutoScroll = true };
        Fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
        Fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
        layout.Controls.Add(Fields, 0, 0);

        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false, Margin = new Padding(0, 12, 0, 0)
        };
        AcceptButton = DialogButton(submit, DialogResult.OK, true);
        CancelButton = DialogButton("Cancel", DialogResult.Cancel, false);
        buttons.Controls.Add((Control)AcceptButton);
        buttons.Controls.Add((Control)CancelButton);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);
    }

    private Button DialogButton(string text, DialogResult result, bool main)
    {
        return new ShelfActionButton
        {
            Colors = Palette, Style = main ? ShelfButtonStyle.Solid : ShelfButtonStyle.Quiet,
            Text = text, DialogResult = result, FlatStyle = FlatStyle.Flat, AutoSize = true,
            MinimumSize = new Size(84, 34), Margin = new Padding(6, 0, 0, 0),
            UseVisualStyleBackColor = false, BackColor = Palette.Window, ForeColor = Palette.Text
        };
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ShelfVisual.ApplyTitleBar(Handle, Palette);
    }

    protected void AddField(string label, Control control, int height = 0)
    {
        var row = Fields.RowCount++;
        Fields.RowStyles.Add(height == 0 ? new RowStyle(SizeType.AutoSize) : new RowStyle(SizeType.Absolute, height));
        var labelControl = new Label
        {
            Text = label, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top,
            Margin = new Padding(0, 8, 8, 5)
        };
        control.AccessibleName = label;
        control.Dock = DockStyle.Fill;
        control.Margin = new Padding(0, 4, 0, 4);
        control.BackColor = Palette.Surface;
        control.ForeColor = Palette.Text;
        Fields.Controls.Add(labelControl, 0, row);
        Fields.Controls.Add(control, 1, row);
    }

    protected void AddFullWidth(Control control, int height = 0)
    {
        var row = Fields.RowCount++;
        Fields.RowStyles.Add(height == 0 ? new RowStyle(SizeType.AutoSize) : new RowStyle(SizeType.Absolute, height));
        control.Dock = DockStyle.Fill;
        control.Margin = new Padding(0, 4, 0, 4);
        Fields.Controls.Add(control, 0, row);
        Fields.SetColumnSpan(control, 2);
    }
}

internal sealed class ShelfPreferences : ShelfDialog
{
    private readonly ComboBox _edge;
    private readonly ComboBox _theme;
    private readonly ComboBox _behavior;
    private readonly ComboBox _effect;
    private readonly ComboBox _font;
    private readonly NumericUpDown _size;
    private readonly CheckBox _group;
    private readonly CheckBox _tray;
    private readonly CheckBox _login;

    internal ShelfPreferences(ShelfSettings settings, ShelfPalette palette)
        : base("Setledge Preferences", "Save", palette, new Size(466, 350))
    {
        _edge = Choice(["Left", "Right"], settings.DockEdge == "Left" ? 0 : 1);
        _theme = Choice(["Follow Windows", "Light", "Dark"], settings.Theme == "Light" ? 1 : settings.Theme == "Dark" ? 2 : 0);
        _behavior = Choice(["As soon as I drag", "When I drag near the edge"], settings.Behavior == "SnapOnProximity" ? 1 : 0);
        _effect = Choice(["Copy", "Move"], settings.DefaultDragEffect == "Move" ? 1 : 0);

        using var fonts = new System.Drawing.Text.InstalledFontCollection();
        var families = fonts.Families.Select(family => family.Name).Append(settings.FontFamily)
            .Distinct(StringComparer.CurrentCultureIgnoreCase).Order(StringComparer.CurrentCultureIgnoreCase).ToArray();
        _font = Choice(families, Math.Max(0, Array.FindIndex(families, name => name.Equals(settings.FontFamily, StringComparison.CurrentCultureIgnoreCase))));
        _size = new NumericUpDown { Minimum = 8, Maximum = 20, Value = Math.Clamp(settings.FontSize, 8, 20) };
        AddField("Dock edge", _edge);
        AddField("Theme", _theme);
        AddField("Show drop strip", _behavior);
        AddField("Default drag-out", _effect);
        AddField("Font family", _font);
        AddField("Font size (pt)", _size);
        _group = AddToggle("Keep files dropped together in one group", settings.GroupMultipleFiles);
        _tray = AddToggle("Show the tray icon", settings.ShowTrayIcon);
        _login = AddToggle("Start Setledge when I sign in", settings.RunAtLogin);
        Fields.RowCount++;
        Fields.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
    }

    private ComboBox Choice(string[] options, int selected)
    {
        var control = new ShelfPicker
        {
            Palette = Palette, DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat, ItemHeight = Font.Height + 8
        };
        control.Items.AddRange(options);
        control.SelectedIndex = selected;
        return control;
    }

    private CheckBox AddToggle(string text, bool value)
    {
        var control = new CheckBox { Text = text, AutoSize = true, Checked = value, ForeColor = Palette.Text };
        AddFullWidth(control);
        return control;
    }

    internal void Apply(ShelfSettings settings)
    {
        var edge = (string)_edge.SelectedItem!;
        if (settings.DockEdge != edge) settings.EdgeOffset = -1;
        settings.DockEdge = edge;
        settings.Theme = _theme.SelectedIndex == 0 ? "Default" : (string)_theme.SelectedItem!;
        settings.Behavior = _behavior.SelectedIndex == 1 ? "SnapOnProximity" : "SnapOnDragStart";
        settings.DefaultDragEffect = (string)_effect.SelectedItem!;
        settings.FontFamily = (string)_font.SelectedItem!;
        settings.FontSize = (int)_size.Value;
        settings.GroupMultipleFiles = _group.Checked;
        settings.ShowTrayIcon = _tray.Checked;
        settings.RunAtLogin = _login.Checked;
    }
}

internal sealed class ShelfItemEditor : ShelfDialog
{
    private readonly TextBox _name = new();
    private readonly TextBox _tags = new();
    private readonly TextBox _group = new();
    private readonly TextBox? _content;
    private readonly Image? _previewImage;

    internal ShelfItemEditor(ShelfItem item, ShelfPalette palette, Font font)
        : base("Edit shelf item", "Save", palette, new Size(500, item.Text is not null || item.Png is not null ? 350 : 238), font)
    {
        _name.Text = item.Name ?? "";
        _name.PlaceholderText = item.Title;
        _tags.Text = item.Tags;
        _group.Text = item.Group;
        AddField("Name", _name);
        AddField("Tags", _tags);
        AddField("Group", _group);
        if (item.Text is not null)
        {
            _content = new TextBox
            {
                Text = item.Text, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, MaxLength = 0
            };
            AddField("Text", _content, 142);
        }
        else if (item.Png is { Length: > 0 } png)
        {
            try
            {
                using var stream = new MemoryStream(png, writable: false);
                using var source = Image.FromStream(stream);
                var scale = Math.Min(1, 368.0 / Math.Max(source.Width, source.Height));
                _previewImage = new Bitmap(source, new Size(Math.Max(1, (int)(source.Width * scale)), Math.Max(1, (int)(source.Height * scale))));
                var preview = new PictureBox
                {
                    Image = _previewImage, SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = "Image preview", BackColor = Palette.Surface
                };
                AddFullWidth(preview, 140);
            }
            catch (ArgumentException) { }
        }

        FormClosing += (_, args) =>
        {
            if (DialogResult != DialogResult.OK || _content is null || !string.IsNullOrWhiteSpace(_content.Text)) return;
            args.Cancel = true;
            _content.Focus();
            MessageBox.Show(this, "Enter some text before saving the item.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
        };
    }

    internal void Apply(ShelfItem item)
    {
        item.Name = string.IsNullOrWhiteSpace(_name.Text) ? null : _name.Text.Trim();
        item.Tags = _tags.Text.Trim();
        item.Group = _group.Text.Trim();
        if (_content is not null) item.Text = _content.Text;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) _previewImage?.Dispose();
    }
}

internal sealed class ShelfFileGroup : ShelfDialog
{
    private readonly ListBox _paths = new();

    internal ShelfFileGroup(ShelfItem item, ShelfPalette palette, Font font)
        : base("Files in " + item.Title, "Open", palette, new Size(540, 315), font)
    {
        _paths.BackColor = Palette.Surface;
        _paths.ForeColor = Palette.Text;
        _paths.HorizontalScrollbar = true;
        _paths.AccessibleName = "Files in group";
        _paths.Items.AddRange(item.Paths);
        _paths.SelectedIndex = 0;
        _paths.DoubleClick += (_, _) =>
        {
            if (_paths.SelectedIndex >= 0)
                DialogResult = DialogResult.OK;
        };
        AddFullWidth(_paths, 212);
    }

    internal string? PathToOpen => _paths.SelectedItem as string;
}

// Keep the Windows dropdown, keyboard search and accessibility tree. Paint the
// closed field and menu rows from the same palette as the rest of the shelf.
internal sealed class ShelfPicker : ComboBox
{
    internal ShelfPalette Palette;

    internal ShelfPicker()
    {
        DrawMode = DrawMode.OwnerDrawFixed;
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        int Px(int n) => ShelfPlacement.Pixels(n, DeviceDpi);
        var bounds = ClientRectangle;
        e.Graphics.Clear(Palette.Window);
        ShelfVisual.FillRounded(e.Graphics, bounds, Px(7), Palette.Well, Focused ? Palette.Accent : null);
        var name = Rectangle.FromLTRB(Px(10), 0, Math.Max(Px(10), Width - Px(30)), Height);
        TextRenderer.DrawText(e.Graphics, Text, Font, name, Palette.Text, CellFlags);
        ShelfIcons.Draw(e.Graphics, ShelfGlyph.Chevron,
            new Rectangle(Width - Px(25), (Height - Px(16)) / 2, Px(16), Px(16)), Palette.Muted);
    }

    protected override void OnDrawItem(DrawItemEventArgs e)
    {
        if (e.Index < 0 || e.Index >= Items.Count) return;
        using var fill = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? Palette.Selected : Palette.Window);
        e.Graphics.FillRectangle(fill, e.Bounds);
        TextRenderer.DrawText(e.Graphics, GetItemText(Items[e.Index]), Font,
            Rectangle.Inflate(e.Bounds, -6, 0), Palette.Text, CellFlags);
    }

    private const TextFormatFlags CellFlags = TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix |
        TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;
}
