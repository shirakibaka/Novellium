namespace Novellium.Tui;

internal static class BoxDrawing
{
    // Cosmos Canvas.DrawChar indexes the bitmap by slot. Our PSF uses CP437.
    internal static char GlyphSlot(char symbol) => symbol switch
    {
        '│' => '\u00B3', '║' => '\u00BA', '╗' => '\u00BB', '╝' => '\u00BC',
        '┐' => '\u00BF', '└' => '\u00C0', '─' => '\u00C4', '╚' => '\u00C8',
        '╔' => '\u00C9', '═' => '\u00CD', '┘' => '\u00D9', '┌' => '\u00DA',
        _ => symbol
    };
}
