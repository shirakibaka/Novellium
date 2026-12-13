using System;

namespace Novellium.Tui;

internal readonly record struct Rect(int X, int Y, int Width, int Height)
{
    internal int Right => X + Width;
    internal int Bottom => Y + Height;
}

internal readonly record struct Cell(char Glyph, UiRole Role);

internal sealed class Surface
{
    internal readonly int Width;
    internal readonly int Height;
    private readonly Cell[] cells;

    internal Surface(int width, int height)
    {
        Width = width;
        Height = height;
        cells = new Cell[width * height];
        Clear();
    }

    internal Cell At(int x, int y) => cells[y * Width + x];
    internal void Clear() => Array.Fill(cells, new Cell(' ', UiRole.Primary));

    internal void Put(int x, int y, char glyph, UiRole role)
    {
        if ((uint)x >= (uint)Width || (uint)y >= (uint)Height) return;
        cells[y * Width + x] = new Cell(char.IsControl(glyph) ? '?' : glyph, role);
    }

    internal void Write(Rect bounds, int row, string text, UiRole role = UiRole.Primary)
    {
        if ((uint)row >= (uint)bounds.Height || bounds.Width <= 0) return;
        text = TextFormat.Clip(TextFormat.CellText(text), bounds.Width);
        for (int i = 0; i < text.Length; i++)
            Put(bounds.X + i, bounds.Y + row, text[i], role);
    }
}
