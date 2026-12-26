namespace Chessington.Client;

/// <summary>
/// Tiny 3x5 pixel font rendered into a nearest-filtered texture atlas for the HUD.
/// Chars 32..94 live in a 16x4 grid of 4x6 cells; cell 63 is solid white (crosshair, bars).
/// </summary>
internal static class PixelFont
{
    public const int Width = 64;
    public const int Height = 24;
    private const int CellW = 4;
    private const int CellH = 6;
    private const int Columns = 16;
    private const int WhiteCell = 63;

    private static readonly Dictionary<char, string[]> Glyphs = new()
    {
        [' '] = new[] { "...", "...", "...", "...", "..." },
        ['!'] = new[] { ".#.", ".#.", ".#.", "...", ".#." },
        ['('] = new[] { ".#.", "#..", "#..", "#..", ".#." },
        [')'] = new[] { ".#.", "..#", "..#", "..#", ".#." },
        ['+'] = new[] { "...", ".#.", "###", ".#.", "..." },
        ['-'] = new[] { "...", "...", "###", "...", "..." },
        ['.'] = new[] { "...", "...", "...", "...", ".#." },
        ['/'] = new[] { "..#", "..#", ".#.", "#..", "#.." },
        [':'] = new[] { "...", ".#.", "...", ".#.", "..." },
        ['?'] = new[] { "##.", "..#", ".#.", "...", ".#." },
        ['['] = new[] { "##.", "#..", "#..", "#..", "##." },
        [']'] = new[] { ".##", "..#", "..#", "..#", ".##" },
        ['<'] = new[] { "..#", ".#.", "#..", ".#.", "..#" },
        ['>'] = new[] { "#..", ".#.", "..#", ".#.", "#.." },
        ['%'] = new[] { "#.#", "..#", ".#.", "#..", "#.#" },

        ['0'] = new[] { "###", "#.#", "#.#", "#.#", "###" },
        ['1'] = new[] { ".#.", "##.", ".#.", ".#.", "###" },
        ['2'] = new[] { "##.", "..#", ".#.", "#..", "###" },
        ['3'] = new[] { "##.", "..#", ".#.", "..#", "##." },
        ['4'] = new[] { "#.#", "#.#", "###", "..#", "..#" },
        ['5'] = new[] { "###", "#..", "##.", "..#", "##." },
        ['6'] = new[] { ".##", "#..", "###", "#.#", "###" },
        ['7'] = new[] { "###", "..#", ".#.", ".#.", ".#." },
        ['8'] = new[] { "###", "#.#", "###", "#.#", "###" },
        ['9'] = new[] { "###", "#.#", "###", "..#", "##." },

        ['A'] = new[] { ".#.", "#.#", "###", "#.#", "#.#" },
        ['B'] = new[] { "##.", "#.#", "##.", "#.#", "##." },
        ['C'] = new[] { ".##", "#..", "#..", "#..", ".##" },
        ['D'] = new[] { "##.", "#.#", "#.#", "#.#", "##." },
        ['E'] = new[] { "###", "#..", "##.", "#..", "###" },
        ['F'] = new[] { "###", "#..", "##.", "#..", "#.." },
        ['G'] = new[] { ".##", "#..", "#.#", "#.#", ".##" },
        ['H'] = new[] { "#.#", "#.#", "###", "#.#", "#.#" },
        ['I'] = new[] { "###", ".#.", ".#.", ".#.", "###" },
        ['J'] = new[] { "..#", "..#", "..#", "#.#", ".#." },
        ['K'] = new[] { "#.#", "#.#", "##.", "#.#", "#.#" },
        ['L'] = new[] { "#..", "#..", "#..", "#..", "###" },
        ['M'] = new[] { "#.#", "###", "###", "#.#", "#.#" },
        ['N'] = new[] { "##.", "#.#", "#.#", "#.#", "#.#" },
        ['O'] = new[] { ".#.", "#.#", "#.#", "#.#", ".#." },
        ['P'] = new[] { "##.", "#.#", "##.", "#..", "#.." },
        ['Q'] = new[] { ".#.", "#.#", "#.#", "##.", ".##" },
        ['R'] = new[] { "##.", "#.#", "##.", "#.#", "#.#" },
        ['S'] = new[] { ".##", "#..", ".#.", "..#", "##." },
        ['T'] = new[] { "###", ".#.", ".#.", ".#.", ".#." },
        ['U'] = new[] { "#.#", "#.#", "#.#", "#.#", "###" },
        ['V'] = new[] { "#.#", "#.#", "#.#", "#.#", ".#." },
        ['W'] = new[] { "#.#", "#.#", "###", "###", "#.#" },
        ['X'] = new[] { "#.#", "#.#", ".#.", "#.#", "#.#" },
        ['Y'] = new[] { "#.#", "#.#", ".#.", ".#.", ".#." },
        ['Z'] = new[] { "###", "..#", ".#.", "#..", "###" },
    };

    public static byte[] BuildTexture()
    {
        var data = new byte[Width * Height * 4];

        // Solid white cell for bars / crosshair.
        for (int dy = 0; dy < CellH; dy++)
        {
            for (int dx = 0; dx < CellW; dx++)
                PutWhite(data, (WhiteCell % Columns) * CellW + dx, (WhiteCell / Columns) * CellH + dy);
        }

        foreach (var (ch, rows) in Glyphs)
        {
            int idx = ch - 32;
            if (idx < 0 || idx >= WhiteCell)
                continue;

            int ox = (idx % Columns) * CellW;
            int oy = (idx / Columns) * CellH;

            for (int gy = 0; gy < 5; gy++)
            {
                for (int gx = 0; gx < 3; gx++)
                {
                    if (rows[gy][gx] == '#')
                        PutWhite(data, ox + gx, oy + (4 - gy));
                }
            }
        }

        return data;
    }

    /// <summary>
    /// UV rect covering the full 3x5 glyph texels at exact texel edges, or null when the char has
    /// no glyph. Nearest sampling then maps every glyph pixel onto an equal scale x scale block;
    /// the old centre-to-centre rect (ox+0.5 .. ox+2.5, oy+0.5 .. oy+4.5) only spanned 2x4 texels,
    /// squeezing the outer columns/rows and stretching the middle ones.
    /// </summary>
    public static (float U0, float V0, float U1, float V1)? GlyphUv(char c)
    {
        int idx = c - 32;
        if (idx < 0 || idx >= WhiteCell)
            return null;

        int ox = (idx % Columns) * CellW;
        int oy = (idx / Columns) * CellH;
        return (
            ox / (float)Width,
            oy / (float)Height,
            (ox + 3) / (float)Width,
            (oy + 5) / (float)Height);
    }

    public static (float U0, float V0, float U1, float V1) WhiteUv()
    {
        float u = ((WhiteCell % Columns) * CellW + 1.5f) / Width;
        float v = ((WhiteCell / Columns) * CellH + 2.5f) / Height;
        return (u, v, u + 0.01f, v + 0.01f);
    }

    private static void PutWhite(byte[] data, int x, int y)
    {
        int i = (y * Width + x) * 4;
        data[i] = 255;
        data[i + 1] = 255;
        data[i + 2] = 255;
        data[i + 3] = 255;
    }
}
