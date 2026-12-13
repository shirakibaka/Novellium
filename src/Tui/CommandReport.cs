using System;
using System.Collections.Generic;
using System.Text;
using Novellium.IO;

namespace Novellium.Tui;

// A short foreground report can be framed without capturing another process's
// output or delaying an arbitrarily large listing.
internal sealed class CommandReport(string title, int width, int height)
{
    private const int MinimumRows = 6;
    private const int MaxCharacters = 12 * 1024;
    private readonly List<(string Text, bool Line, ConsoleColor? Color)> parts = new();
    private readonly StringBuilder body = new();
    private int rows;
    private bool streaming;

    internal void Write(string text, bool line, ConsoleColor? color)
    {
        if (!streaming)
        {
            foreach (char c in text)
            {
                if (char.IsControl(c) && c != '\n')
                {
                    FlushPlain(heading: false);
                    break;
                }
            }

            if (!streaming && body.Length + (long)text.Length + 1 <= MaxCharacters &&
                parts.Count < MaxCharacters)
            {
                parts.Add((text, line, color));
                body.Append(text);
                foreach (char c in text)
                    if (c == '\n') rows++;
                if (line)
                {
                    body.Append('\n');
                    rows++;
                }
                if (rows + 3 > height) FlushPlain(heading: true);
                return;
            }

            if (!streaming) FlushPlain(heading: true);
        }
        Output.WriteReportPart(text, line, color);
    }

    internal void Finish()
    {
        if (streaming || parts.Count == 0) return;
        if (rows < MinimumRows || body.Length == 0 || body[body.Length - 1] != '\n')
        {
            FlushPlain(heading: false);
            return;
        }

        string[] lines = body.ToString(0, body.Length - 1).Split('\n');
        string label = " " + title + " ";
        int contentWidth = Math.Max(24, label.Length);
        foreach (string line in lines) contentWidth = Math.Max(contentWidth, line.Length);
        if (contentWidth + 4 > width)
        {
            FlushPlain(heading: true);
            return;
        }

        char horizontal = BoxDrawing.GlyphSlot('─');
        char vertical = BoxDrawing.GlyphSlot('│');
        StringBuilder frame = new();
        frame.Append(BoxDrawing.GlyphSlot('┌')).Append(horizontal).Append(label)
            .Append(horizontal, contentWidth + 1 - label.Length).Append(BoxDrawing.GlyphSlot('┐')).Append('\n');
        foreach (string line in lines)
            frame.Append(vertical).Append(' ').Append(line)
                .Append(' ', contentWidth - line.Length).Append(' ').Append(vertical).Append('\n');
        frame.Append(BoxDrawing.GlyphSlot('└')).Append(horizontal, contentWidth + 2)
            .Append(BoxDrawing.GlyphSlot('┘'));
        Output.WriteReportPart(frame.ToString(), true, Theme.Foreground(UiRole.Primary));
    }

    private void FlushPlain(bool heading)
    {
        streaming = true;
        if (heading && rows >= MinimumRows)
        {
            string label = "[ " + title + " ] ";
            char horizontal = BoxDrawing.GlyphSlot('─');
            Output.WriteReportPart(label + new string(horizontal, Math.Max(0, Math.Min(width, 72) - label.Length)),
                true, Theme.Foreground(UiRole.Heading));
        }
        foreach (var (text, line, color) in parts)
            Output.WriteReportPart(text, line, color);
        parts.Clear();
        body.Clear();
    }
}
