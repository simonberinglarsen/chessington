namespace Chessington.Client;

/// <summary>
/// Procedural stone-block logo for "CHESSINGTON" in the style of classic voxel game logos:
/// chunky carved block letters, bevel highlights, cracks, dark extruded depth and a black outline.
/// Built once at startup as a small RGBA texture and drawn with nearest filtering.
/// </summary>
internal static class GameLogo
{
    public const int Width = 272;
    public const int Height = 42;

    private const int Cell = 4;        // texture pixels per font cell
    private const int GlyphW = 5;
    private const int GlyphH = 7;
    private const int Spacing = 1;     // cells between letters
    private const int OriginX = 7;     // texture x of the first letter's left edge
    private const int OriginY = 3;     // texture y (row 0 = top)
    private const int Depth = 6;       // extrusion texels

    private static readonly string[] Word =
    {
        "C", "H", "E", "S", "S", "I", "N", "G", "T", "O", "N",
    };

    private static readonly Dictionary<char, string[]> Glyphs = new()
    {
        ['C'] = new[] { ".###.", "#...#", "#....", "#....", "#....", "#...#", ".###." },
        ['H'] = new[] { "#...#", "#...#", "#...#", "#####", "#...#", "#...#", "#...#" },
        ['E'] = new[] { "#####", "#....", "#....", "####.", "#....", "#....", "#####" },
        ['S'] = new[] { ".####", "#....", "#....", ".###.", "....#", "....#", "####." },
        ['I'] = new[] { "#####", "..#..", "..#..", "..#..", "..#..", "..#..", "#####" },
        ['N'] = new[] { "#...#", "##..#", "##..#", "#.#.#", "#..##", "#..##", "#...#" },
        ['G'] = new[] { ".###.", "#...#", "#....", "#.###", "#...#", "#...#", ".###." },
        ['T'] = new[] { "#####", "..#..", "..#..", "..#..", "..#..", "..#..", "..#.." },
        ['O'] = new[] { ".###.", "#...#", "#...#", "#...#", "#...#", "#...#", ".###." },
    };

    public static byte[] Build()
    {
        var pixels = new byte[Width * Height * 4];
        var front = new bool[Width, Height];
        var letters = new bool[Word.Length, GlyphW, GlyphH];

        // 1) Rasterise the front faces of every letter cell.
        for (int li = 0; li < Word.Length; li++)
        {
            string[] glyph = Glyphs[Word[li][0]];
            int lx = OriginX + li * (GlyphW + Spacing) * Cell;
            for (int gy = 0; gy < GlyphH; gy++)
            {
                for (int gx = 0; gx < GlyphW; gx++)
                {
                    if (glyph[gy][gx] != '#')
                        continue;
                    letters[li, gx, gy] = true;
                    int px0 = lx + gx * Cell;
                    int py0 = OriginY + gy * Cell;
                    for (int ty = 0; ty < Cell; ty++)
                    {
                        for (int tx = 0; tx < Cell; tx++)
                            front[px0 + tx, py0 + ty] = true;
                    }
                }
            }
        }

        // 2) Silhouette = front faces + extruded depth (shifted down and slightly left).
        var silhouette = new bool[Width, Height];
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                if (!front[x, y])
                    continue;
                silhouette[x, y] = true;
                for (int k = 1; k <= Depth; k++)
                {
                    int sx = x - (k + 1) / 2;
                    int sy = y + k;
                    if (sx >= 0 && sx < Width && sy >= 0 && sy < Height)
                        silhouette[sx, sy] = true;
                }
            }
        }

        // 3) Black outline around the whole silhouette (radius ~2 texels).
        const int OutlineRadius = 2;
        for (int y = 0; y < Height; y++)
        {
            for (int x = 0; x < Width; x++)
            {
                if (silhouette[x, y] || IsNear(silhouette, x, y, OutlineRadius))
                    Set(pixels, x, y, 0.015f, 0.015f, 0.02f);
            }
        }

        // 4) Dark extruded side faces (back to front so nearer layers win).
        for (int k = Depth; k >= 1; k--)
        {
            float shade = 0.50f - 0.04f * (k - 1);
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    if (!front[x, y])
                        continue;
                    int sx = x - (k + 1) / 2;
                    int sy = y + k;
                    if (sx < 0 || sx >= Width || sy < 0 || sy >= Height || front[sx, sy])
                        continue;
                    float n = (Hash(x, y, k) - 0.5f) * 0.05f;
                    float c = Math.Clamp(shade + n, 0f, 1f);
                    Set(pixels, sx, sy, c * 0.97f, c * 0.96f, c * 1.01f);
                }
            }
        }

        // 5) Carved cracks, computed per letter as short random walks inside the stone.
        var cracks = new bool[Width, Height];
        var rng = new Random(20261225);
        for (int li = 0; li < Word.Length; li++)
        {
            int lx = OriginX + li * (GlyphW + Spacing) * Cell;
            int crackCount = Word[li] == "I" ? 1 : 2;
            for (int c = 0; c < crackCount; c++)
                CarveCrack(front, cracks, rng, lx, OriginY, GlyphW * Cell, GlyphH * Cell);
        }

        // 6) Stone front faces with block bevels, per-pixel grain and cracks.
        for (int li = 0; li < Word.Length; li++)
        {
            int lx = OriginX + li * (GlyphW + Spacing) * Cell;
            for (int gy = 0; gy < GlyphH; gy++)
            {
                for (int gx = 0; gx < GlyphW; gx++)
                {
                    if (!letters[li, gx, gy])
                        continue;

                    bool up = gy > 0 && letters[li, gx, gy - 1];
                    bool down = gy < GlyphH - 1 && letters[li, gx, gy + 1];
                    bool left = gx > 0 && letters[li, gx - 1, gy];
                    bool right = gx < GlyphW - 1 && letters[li, gx + 1, gy];
                    float cellTone = 0.60f + (Hash(li, gx, gy) - 0.5f) * 0.06f;

                    for (int ty = 0; ty < Cell; ty++)
                    {
                        for (int tx = 0; tx < Cell; tx++)
                        {
                            int x = lx + gx * Cell + tx;
                            int y = OriginY + gy * Cell + ty;

                            float v = cellTone;
                            if (!up && ty == 0) v += 0.15f;
                            else if (!up && ty == 1) v += 0.05f;
                            if (!left && tx == 0) v += 0.10f;
                            else if (!left && tx == 1) v += 0.03f;
                            if (!down && ty == Cell - 1) v -= 0.13f;
                            else if (!down && ty == Cell - 2) v -= 0.04f;
                            if (!right && tx == Cell - 1) v -= 0.10f;
                            else if (!right && tx == Cell - 2) v -= 0.03f;

                            v += (Hash(x, y, li + 31) - 0.5f) * 0.055f;

                            if (cracks[x, y])
                            {
                                float d = 0.23f + (Hash(x, y, 77) - 0.5f) * 0.05f;
                                Set(pixels, x, y, d * 0.98f, d * 0.98f, d * 1.04f);
                            }
                            else
                            {
                                float c = Math.Clamp(v, 0.22f, 0.94f);
                                Set(pixels, x, y, c * 0.98f, c * 0.97f, c * 1.00f);
                            }
                        }
                    }
                }
            }
        }

        return pixels;
    }

    private static void CarveCrack(bool[,] front, bool[,] cracks, Random rng, int bx, int by, int bw, int bh)
    {
        // Candidate starting texels: glyph texels touching open space (cracks start at an edge).
        var starts = new List<(int X, int Y)>();
        for (int y = by; y < by + bh; y++)
        {
            for (int x = bx; x < bx + bw; x++)
            {
                if (!front[x, y])
                    continue;
                bool edge = (x > 0 && !front[x - 1, y]) || (x < Width - 1 && !front[x + 1, y])
                    || (y > 0 && !front[x, y - 1]) || (y < Height - 1 && !front[x, y + 1]);
                if (edge)
                    starts.Add((x, y));
            }
        }

        if (starts.Count == 0)
            return;

        (int X, int Y) cur = starts[rng.Next(starts.Count)];
        (int Dx, int Dy)[] dirs = { (1, 0), (-1, 0), (0, 1), (0, -1) };
        (int Dx, int Dy) dir = default;
        bool hasDir = false;
        int length = rng.Next(5, 10);

        for (int step = 0; step < length; step++)
        {
            cracks[cur.X, cur.Y] = true;

            if (!hasDir || rng.NextDouble() < 0.30)
            {
                // Prefer stepping inward (away from the open boundary) or turning.
                var options = new List<(int Dx, int Dy)>(4);
                foreach ((int Dx, int Dy) d in dirs)
                {
                    int nx = cur.X + d.Dx;
                    int ny = cur.Y + d.Dy;
                    if (nx >= bx && nx < bx + bw && ny >= by && ny < by + bh && front[nx, ny])
                        options.Add(d);
                }

                if (options.Count == 0)
                    break;
                dir = options[rng.Next(options.Count)];
                hasDir = true;
            }

            int x2 = cur.X + dir.Dx;
            int y2 = cur.Y + dir.Dy;
            if (x2 < bx || x2 >= bx + bw || y2 < by || y2 >= by + bh || !front[x2, y2])
                break;
            cur = (x2, y2);
        }
    }

    private static bool IsNear(bool[,] mask, int x, int y, int radius)
    {
        for (int dy = -radius; dy <= radius; dy++)
        {
            for (int dx = -radius; dx <= radius; dx++)
            {
                if (dx * dx + dy * dy > radius * radius + 1)
                    continue;
                int nx = x + dx;
                int ny = y + dy;
                if (nx >= 0 && nx < Width && ny >= 0 && ny < Height && mask[nx, ny])
                    return true;
            }
        }

        return false;
    }

    private static void Set(byte[] pixels, int x, int y, float r, float g, float b)
    {
        int i = (y * Width + x) * 4;
        pixels[i] = (byte)Math.Clamp((int)MathF.Round(r * 255f), 0, 255);
        pixels[i + 1] = (byte)Math.Clamp((int)MathF.Round(g * 255f), 0, 255);
        pixels[i + 2] = (byte)Math.Clamp((int)MathF.Round(b * 255f), 0, 255);
        pixels[i + 3] = 255;
    }

    private static float Hash(int a, int b, int c)
    {
        unchecked
        {
            uint h = (uint)(a * 374761393 + b * 668265263 + c * 1274126177);
            h = (h ^ (h >> 13)) * 1274126177u;
            h ^= h >> 16;
            return (h & 0xFFFFFF) / (float)0x1000000;
        }
    }
}
