# Console font

`spleen-8x16-cp437.psf` contains the CP437 bitmap from
[Spleen 2.2.0](https://github.com/fcambus/spleen/releases/tag/2.2.0).
The release archive includes `cp437/spleen-8x16-ibm-437.bdf`.
Each glyph's 16 one-byte bitmap rows are stored at the BDF `ENCODING`
slot, with blank rows for any undefined slots. The four-byte PSF1
header is `36 04 00 10`, followed by the 256 glyphs in slot order.
The [Spleen license](Spleen-LICENSE.txt) covers the bitmap.

Cosmos loads the embedded resource through `CosmosDefaultFont`.
Dashboard keeps Unicode box-drawing characters in its cells and maps
them to CP437 slots in `BoxDrawing.GlyphSlot`. This preserves distinct
single and double lines. The general-purpose Spleen PSFU maps several
double-line Unicode characters to their single-line counterparts.
