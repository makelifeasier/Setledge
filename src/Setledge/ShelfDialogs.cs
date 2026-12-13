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
            ? new(Rgb(0x181D1B), Rgb(0x222925), Rgb(0x2A3832), Rgb(0xF0F3EE), Rgb(0xAFBDB5),
                Rgb(0x394640), Rgb(0x81968C), Rgb(0xA4D7C6), Rgb(0x314C42), Rgb(0x2A3732), Rgb(0xFFC1C3))
            : new(Rgb(0xF3F2ED), Rgb(0xFCFCF9), Rgb(0xE8EFE9), Rgb(0x192622), Rgb(0x52635C),
                Rgb(0xDBE0D8), Rgb(0x75877E), Rgb(0x315F57), Rgb(0xDBEBE2), Rgb(0xE8EEE8), Rgb(0x983F46));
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

internal enum ShelfButtonStyle { Quiet, Accent, Solid }

internal sealed class ShelfActionButton : Button
{
    internal ShelfPalette Colors;
    internal ShelfButtonStyle Style;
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
        if (SystemInformation.HighContrast)
        {
            base.OnPaint(e);
            return;
        }

        Color background = Parent?.BackColor ?? Colors.Window;
        e.Graphics.Clear(background);
        bool solid = Style == ShelfButtonStyle.Solid;
        var fill = !Enabled ? background
            : _pressed ? Colors.Selected
            : solid && !_hovered ? Colors.Accent
            : _hovered ? Colors.Hover
            : Style == ShelfButtonStyle.Quiet ? background : Colors.PinnedSurface;
        var text = !Enabled ? Colors.Muted
            : solid && !_hovered && !_pressed ? Colors.AccentText
            : Style == ShelfButtonStyle.Quiet ? Colors.Text : Colors.Accent;
        Color? border = Focused && ShowFocusCues ? Colors.Control : null;
        if (fill != background || border is not null)
            ShelfVisual.FillRounded(e.Graphics, ClientRectangle, Math.Max(3, 7 * DeviceDpi / 96), fill, border);
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, text,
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
        : base("Setledge Preferences", "Save", palette, new Size(486, 390))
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
        var control = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            DrawMode = DrawMode.OwnerDrawFixed,
            ItemHeight = Font.Height + 4
        };
        control.DrawItem += (_, e) =>
        {
            if (e.Index < 0) return;
            using var back = new SolidBrush(e.State.HasFlag(DrawItemState.Selected) ? Palette.Selected : Palette.Surface);
            e.Graphics.FillRectangle(back, e.Bounds);
            TextRenderer.DrawText(e.Graphics, control.GetItemText(control.Items[e.Index]), e.Font ?? Font,
                e.Bounds, Palette.Text, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            e.DrawFocusRectangle();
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
