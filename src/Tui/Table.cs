using System;
using System.Text;

namespace Novellium.Tui;

internal enum ColumnAlignment { Left, Right }

internal readonly record struct Column(string Heading, int Width = 0, ColumnAlignment Align = ColumnAlignment.Left)
{
    internal string Format(string value) =>
        Align == ColumnAlignment.Right ? value.PadLeft(Width) : value.PadRight(Width);
}

internal static class Table
{
    internal static string Header(Column[] columns)
    {
        StringBuilder text = new();
        for (int i = 0; i < columns.Length; i++)
            Append(text, columns[i], columns[i].Heading, i);
        return text.ToString();
    }

    internal static string Row(Column[] columns, params string[] values)
    {
        if (values.Length != columns.Length)
            throw new ArgumentException("Expected one value for each table column.", nameof(values));

        StringBuilder text = new();
        for (int i = 0; i < columns.Length; i++)
            Append(text, columns[i], values[i], i);
        return text.ToString();
    }

    private static void Append(StringBuilder text, Column column, string value, int index)
    {
        if (index != 0) text.Append("  ");
        text.Append(column.Format(value));
    }
}
