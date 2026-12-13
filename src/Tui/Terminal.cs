using System;
using System.Drawing;
using Cosmos.Kernel.System.Graphics;
using Cosmos.Kernel.System.Graphics.Fonts;
using Novellium.IO;

namespace Novellium.Tui;

internal sealed class Terminal : IDisposable
{
    internal readonly int Width;
    internal readonly int Height;
    private readonly ConsoleColor foreground = Console.ForegroundColor;
    private readonly ConsoleColor background = Console.BackgroundColor;
    private readonly bool cursorVisible = Console.CursorVisible;
    private readonly int pid;
    private readonly Canvas canvas = KernelConsole.Default.Canvas;
    private readonly Font font = KernelConsole.Default.Font;

    internal Terminal(int pid)
    {
        this.pid = pid;
        Width = Math.Min(Console.WindowWidth, Console.BufferWidth) - 1;
        Height = Math.Min(Console.WindowHeight, Console.BufferHeight);
    }

    internal bool TryOpen()
    {
        if (!Output.TryBeginFullscreen(pid)) return false;
        try
        {
            Console.CursorVisible = false;
            Console.BackgroundColor = ConsoleColor.Black;
            Console.Clear();
            Console.SetCursorPosition(1, 1);
            if (Console.CursorLeft != 1 || Console.CursorTop != 1)
                throw new InvalidOperationException("cursor positioning unavailable");
            return true;
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    internal static bool KeyAvailable => Console.KeyAvailable;
    internal static ConsoleKeyInfo ReadKey() => Console.ReadKey(true);

    // Draw changed cells on the Cosmos back buffer and publish once per frame.
    internal void Write(int x, int y, UiRole role, char[] text, int length)
    {
        int left = x * font.Width;
        int top = y * font.Height;
        Color foreground = ToColor(Theme.Foreground(role));
        Color background = ToColor(Theme.Background(role));
        canvas.DrawFilledRectangle(background, left, top, length * font.Width, font.Height);
        for (int i = 0; i < length; i++)
            if (text[i] != ' ')
                canvas.DrawChar(BoxDrawing.GlyphSlot(text[i]), font, foreground, left + i * font.Width, top);
    }

    private static Color ToColor(ConsoleColor color) => color switch
    {
        ConsoleColor.Black => Color.Black,
        ConsoleColor.Gray => Color.Silver,
        _ => Color.White
    };

    internal void Display() => canvas.Display();

    public void Dispose()
    {
        try
        {
            Console.ForegroundColor = foreground;
            Console.BackgroundColor = background;
            Console.Clear();
            Console.CursorVisible = cursorVisible;
        }
        finally
        {
            Output.EndFullscreen(pid);
        }
    }
}

internal sealed class Renderer(Terminal terminal)
{
    private readonly int width = terminal.Width;
    private readonly int height = terminal.Height;
    private Surface previous = new(terminal.Width, terminal.Height);
    private Surface current = new(terminal.Width, terminal.Height);
    private readonly char[] run = new char[terminal.Width];

    internal Surface BeginFrame()
    {
        current.Clear();
        return current;
    }

    internal void Present()
    {
        bool changed = false;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width;)
            {
                Cell cell = current.At(x, y);
                if (cell == previous.At(x, y))
                {
                    x++;
                    continue;
                }

                int start = x;
                do
                {
                    run[x - start] = current.At(x, y).Glyph;
                    x++;
                } while (x < width && current.At(x, y).Role == cell.Role &&
                    current.At(x, y) != previous.At(x, y));
                terminal.Write(start, y, cell.Role, run, x - start);
                changed = true;
            }
        }

        (previous, current) = (current, previous);
        if (changed) terminal.Display();
    }
}
