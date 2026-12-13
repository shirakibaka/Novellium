using System;

namespace Novellium.Tui;

internal static class Layout
{
    internal static Rect[]? Panels(int width, int height)
    {
        if (width < 32) return null;
        int available = height - 2;
        if (width >= 98 && available >= 4)
        {
            int w = (width - 2) / 3;
            int extra = (width - 2) % 3;
            int left = w + (extra > 0 ? 1 : 0);
            int middle = w + (extra > 1 ? 1 : 0);
            return [new(0, 0, left, available), new(left + 1, 0, middle, available),
                new(left + middle + 2, 0, w, available)];
        }

        if (width >= 64 && available >= 9)
        {
            int left = width / 2;
            int top = available / 2;
            return [new(0, 0, left, top), new(left + 1, 0, width - left - 1, top),
                new(0, top + 1, width, available - top - 1)];
        }

        if (available < 14) return null;
        int h = (available - 2) / 3;
        int remainder = (available - 2) % 3;
        int first = h + (remainder > 0 ? 1 : 0);
        int second = h + (remainder > 1 ? 1 : 0);
        return [new(0, 0, width, first), new(0, first + 1, width, second),
            new(0, first + second + 2, width, h)];
    }
}

internal static class Widgets
{
    internal static Rect Frame(Surface surface, Rect bounds, string title, bool focused)
    {
        if (bounds.Width < 5 || bounds.Height < 3) return default;
        UiRole role = focused ? UiRole.Focus : UiRole.Border;
        var frame = focused ? "╔═╗║╚╝" : "┌─┐│└┘";
        for (int x = bounds.X; x < bounds.Right; x++)
        {
            bool left = x == bounds.X;
            bool right = x == bounds.Right - 1;
            surface.Put(x, bounds.Y, frame[left ? 0 : right ? 2 : 1], role);
            surface.Put(x, bounds.Bottom - 1, frame[left ? 4 : right ? 5 : 1], role);
        }

        for (int y = bounds.Y + 1; y < bounds.Bottom - 1; y++)
        {
            surface.Put(bounds.X, y, frame[3], role);
            surface.Put(bounds.Right - 1, y, frame[3], role);
        }

        Rect label = new(bounds.X + 2, bounds.Y, bounds.Width - 4, 1);
        title = TextFormat.Clip(TextFormat.CellText(title), label.Width - 2);
        surface.Write(label, 0, focused ? "[" + title + "]" : " " + title + " ", role);
        return new Rect(bounds.X + 2, bounds.Y + 1, bounds.Width - 4, bounds.Height - 2);
    }

    internal static void KeyBar(Surface surface, int row)
    {
        string keys = "Tab Next  Shift+Tab/P Prev  1 Catalog  2 Log  3 Jobs  R Refresh  Esc Shell";
        if (keys.Length > surface.Width) keys = "Tab/P  1-3  R Refresh  Esc Shell";
        surface.Write(new Rect(0, row, surface.Width, 1), 0, keys, UiRole.Hint);
    }
}
