using System.Drawing.Drawing2D;

namespace Setledge;

internal enum ShelfGlyph
{
    None, Mark, Pin, Unpin, Settings, Hide, Search, Add, Clear, Remove, Undo,
    Paste, Collect, Up, Down, Edit, Text, Document, Stack, Image, Tray, Chevron
}

internal static class ShelfIcons
{
    // Draw on a 24-unit grid. The same shapes are used at every Windows scale.
    internal static void Draw(Graphics g, ShelfGlyph glyph, Rectangle box, Color color)
    {
        if (box.Width < 1 || box.Height < 1) return;
        var state = g.Save();
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TranslateTransform(box.X, box.Y);
        g.ScaleTransform(box.Width / 24f, box.Height / 24f);
        using var pen = new Pen(color, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        void Line(params Point[] points) => g.DrawLines(pen, points);
        switch (glyph)
        {
            case ShelfGlyph.Mark:
                using (var brush = new SolidBrush(color))
                    g.FillPolygon(brush, [new Point(1, 7), new(12, 1), new(23, 7), new(12, 13)]);
                pen.Width = 2.6f;
                Line(new(2, 12), new(12, 17), new(22, 12));
                Line(new(2, 17), new(12, 22), new(22, 17));
                break;
            case ShelfGlyph.Pin:
            case ShelfGlyph.Unpin:
                Line(new(6, 3), new(18, 3));
                Line(new(8, 3), new(8, 10), new(5, 13), new(5, 15), new(19, 15), new(19, 13), new(16, 10), new(16, 3));
                Line(new(12, 15), new(12, 22));
                if (glyph == ShelfGlyph.Unpin) Line(new(2, 2), new(22, 22));
                break;
            case ShelfGlyph.Settings:
                Line(new(3, 7), new(6, 7)); Line(new(12, 7), new(21, 7));
                Line(new(3, 17), new(12, 17)); Line(new(18, 17), new(21, 17));
                g.DrawEllipse(pen, 6, 4, 6, 6); g.DrawEllipse(pen, 12, 14, 6, 6);
                break;
            case ShelfGlyph.Hide: Line(new(4, 12), new(20, 12)); break;
            case ShelfGlyph.Search:
                g.DrawEllipse(pen, 3, 3, 14, 14); Line(new(15, 15), new(21, 21)); break;
            case ShelfGlyph.Add:
                Line(new(4, 12), new(20, 12)); Line(new(12, 4), new(12, 20)); break;
            case ShelfGlyph.Clear:
                Line(new(3, 6), new(21, 6)); Line(new(9, 3), new(15, 3));
                Line(new(5, 6), new(6, 21), new(18, 21), new(19, 6));
                Line(new(10, 10), new(10, 17)); Line(new(14, 10), new(14, 17)); break;
            case ShelfGlyph.Remove:
                Line(new(5, 5), new(19, 19)); Line(new(5, 19), new(19, 5)); break;
            case ShelfGlyph.Undo:
                Line(new(9, 4), new(3, 10), new(9, 16)); Line(new(3, 10), new(16, 10));
                g.DrawArc(pen, 11, 10, 10, 10, -90, 180); Line(new(16, 20), new(12, 20)); break;
            case ShelfGlyph.Paste:
                Line(new(8, 5), new(5, 5), new(5, 21), new(19, 21), new(19, 5), new(16, 5));
                g.DrawRectangle(pen, 8, 2, 8, 5);
                Line(new(9, 12), new(15, 12)); Line(new(9, 16), new(13, 16)); break;
            case ShelfGlyph.Collect:
                Line(new(14, 20), new(3, 20), new(3, 5), new(10, 5), new(12, 8), new(21, 8), new(21, 12));
                Line(new(15, 17), new(23, 17)); Line(new(19, 13), new(19, 21)); break;
            case ShelfGlyph.Up:
            case ShelfGlyph.Down:
                if (glyph == ShelfGlyph.Down) { g.TranslateTransform(24, 24); g.RotateTransform(180); }
                Line(new(5, 11), new(12, 4), new(19, 11)); Line(new(12, 4), new(12, 20)); break;
            case ShelfGlyph.Edit:
                Line(new(4, 20), new(5, 15), new(17, 3), new(21, 7), new(9, 19), new(4, 20));
                Line(new(14, 6), new(18, 10)); break;
            case ShelfGlyph.Text:
                Line(new(4, 8), new(4, 5), new(20, 5), new(20, 8)); Line(new(12, 5), new(12, 20));
                Line(new(8, 20), new(16, 20)); break;
            case ShelfGlyph.Document:
                Line(new(5, 2), new(14, 2), new(19, 7), new(19, 22), new(5, 22), new(5, 2));
                Line(new(14, 2), new(14, 7), new(19, 7)); Line(new(9, 12), new(15, 12));
                Line(new(9, 16), new(13, 16)); break;
            case ShelfGlyph.Stack:
                g.DrawRectangle(pen, 3, 7, 14, 14); Line(new(7, 3), new(21, 3), new(21, 17)); break;
            case ShelfGlyph.Image:
                g.DrawRectangle(pen, 3, 4, 18, 16); g.DrawEllipse(pen, 7, 8, 3, 3);
                Line(new(6, 20), new(15, 11), new(21, 17)); break;
            case ShelfGlyph.Tray:
                Line(new(3, 13), new(9, 13), new(10, 16), new(14, 16), new(15, 13), new(21, 13));
                Line(new(3, 13), new(6, 5), new(18, 5), new(21, 13), new(21, 20), new(3, 20), new(3, 13)); break;
            case ShelfGlyph.Chevron: Line(new(6, 9), new(12, 15), new(18, 9)); break;
        }
        g.Restore(state);
    }

    internal static Rectangle Center(Rectangle rect, int size) =>
        new(rect.X + (rect.Width - size) / 2, rect.Y + (rect.Height - size) / 2, size, size);

    internal static ShelfGlyph Kind(ShelfItem item) => item.Paths.Length switch
    {
        > 1 => ShelfGlyph.Stack,
        1 => ShelfGlyph.Document,
        _ => item.Png is not null ? ShelfGlyph.Image : ShelfGlyph.Text
    };
}
