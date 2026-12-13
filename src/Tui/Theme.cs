using System;

namespace Novellium.Tui;

internal enum UiRole : byte { Primary, Secondary, Heading, Border, Focus, Selected, Success, Warning, Error, Hint }

internal static class Theme
{
    internal static ConsoleColor Foreground(UiRole role) => role switch
    {
        UiRole.Secondary or UiRole.Border or UiRole.Hint => ConsoleColor.Gray,
        UiRole.Selected => ConsoleColor.Black,
        _ => ConsoleColor.White
    };

    internal static ConsoleColor Background(UiRole role)
        => role == UiRole.Selected ? ConsoleColor.White : ConsoleColor.Black;
}

internal static class TextFormat
{
    internal static string Clip(string text, int width)
    {
        if (width <= 0) return "";
        if (text.Length <= width) return text;
        return width <= 3 ? text[..width] : text[..(width - 3)] + "...";
    }

    internal static string CellText(string text)
    {
        // The dashboard targets a one-cell ASCII alphabet on all console fonts.
        char[]? cells = null;
        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] is >= ' ' and <= '~') continue;
            cells ??= text.ToCharArray();
            cells[i] = '?';
        }
        return cells == null ? text : new string(cells);
    }
}
