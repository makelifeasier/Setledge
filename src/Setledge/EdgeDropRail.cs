namespace Setledge;

internal sealed class EdgeDropRail : Form
{
    private bool _active;
    private bool _over;
    private ShelfPalette _palette;

    internal EdgeDropRail()
    {
        Name = "SetledgeRail";
        Text = "Setledge trigger";
        AccessibleName = "Setledge edge drop strip";
        AccessibleDescription = "Click to open the shelf. While dragging, drop here or hold to open the shelf.";
        FormBorderStyle = FormBorderStyle.None;
        AutoScaleMode = AutoScaleMode.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        AllowDrop = true;
        DoubleBuffered = true;
    }

    internal event Action<bool>? DragPresenceChanged;
    internal event Func<ShelfItem, bool>? ItemDropped;
    internal bool IsDropStrip => _active;

    internal void UpdateAppearance(string theme, bool active)
    {
        _palette = ShelfPalette.From(theme);
        _active = active;
        if (!active) SetHover(false);
        Invalidate();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var value = base.CreateParams;
            value.ExStyle |= 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW.
            return value;
        }
    }

    protected override void OnDragEnter(DragEventArgs e) => UpdateDrag(e);
    protected override void OnDragOver(DragEventArgs e) => UpdateDrag(e);
    protected override void OnDragLeave(EventArgs e) => SetHover(false);

    protected override void OnDragDrop(DragEventArgs e)
    {
        var canDrop = CanDrop(e);
        SetHover(false);
        e.Effect = canDrop && OleTransfer.Read(e.Data) is { } item && ItemDropped?.Invoke(item) == true
            ? DragDropEffects.Copy
            : DragDropEffects.None;
    }

    private bool CanDrop(DragEventArgs e) =>
        _active && (e.AllowedEffect & DragDropEffects.Copy) != 0 && OleTransfer.CanRead(e.Data);

    private void UpdateDrag(DragEventArgs e)
    {
        var accepted = CanDrop(e);
        e.Effect = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        SetHover(accepted);
    }

    private void SetHover(bool over)
    {
        if (_over == over) return;
        _over = over;
        Invalidate();
        DragPresenceChanged?.Invoke(over);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(_over ? _palette.Selected : _palette.Surface);
        if (!_active)
        {
            int width = Math.Max(1, Width / 3);
            int height = Math.Min(Height, ShelfPlacement.Pixels(22, DeviceDpi));
            using var grip = new SolidBrush(_palette.Muted);
            e.Graphics.FillRectangle(grip, (Width - width) / 2, (Height - height) / 2, width, height);
            return;
        }
        using var border = new Pen(_over ? _palette.Accent : _palette.Control);
        var rect = Rectangle.Inflate(ClientRectangle, -1, -1);
        e.Graphics.DrawRectangle(border, rect);
        int unit = Math.Max(1, ShelfPlacement.Pixels(5, DeviceDpi));
        int center = rect.Left + rect.Width / 2;
        int top = rect.Top + rect.Height / 2 - unit * 3;
        using var symbol = new Pen(_palette.Accent, Math.Max(1, DeviceDpi / 72f));
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        e.Graphics.DrawLine(symbol, center, top, center, top + unit * 2);
        e.Graphics.DrawLines(symbol,
            [new Point(center - unit, top + unit), new Point(center, top + 2 * unit), new Point(center + unit, top + unit)]);
        e.Graphics.DrawLines(symbol,
            [new Point(center - 2 * unit, top + unit * 2), new Point(center - 2 * unit, top + unit * 3),
             new Point(center + 2 * unit, top + unit * 3), new Point(center + 2 * unit, top + unit * 2)]);
        var label = Rectangle.FromLTRB(rect.Left, rect.Top + unit * 3, rect.Right, rect.Bottom);
        TextRenderer.DrawText(e.Graphics, "Drop here", Font, label, _palette.Text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}
