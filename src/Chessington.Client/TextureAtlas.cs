namespace Chessington.Client;

/// <summary>Tile slots inside the 4x4, 16px-per-tile texture atlas.</summary>
internal enum BlockTexture
{
    GrassTop = 0,
    LightTile = 1,
    DarkTile = 2,
    DiamondOre = 3,
    WhiteWool = 4,
    BlackWool = 5,
    GrassSide = 6,
    StoneSide = 7,
    Solid = 8,
    GrassBlade = 9,
    FlowerRed = 10,
    FlowerYellow = 11,
    FlowerBlue = 12,
}

/// <summary>
/// Generates a Minecraft-style 16x16 pixel-art atlas in code (no asset files yet).
/// </summary>
internal static class TextureAtlas
{
    public const int TileSize = 16;
    public const int Columns = 4;
    public const int Rows = 4;
    public const int Width = TileSize * Columns;
    public const int Height = TileSize * Rows;

    public static byte[] Build()
    {
        var data = new byte[Width * Height * 4];

        // Painted pixels are written opaque by Put(); cut-out foliage tiles simply leave the
        // remaining pixels fully transparent (alpha 0), which the world shader alpha-tests.
        for (int i = 0; i < Columns * Rows; i++)
            PaintTile((BlockTexture)i, data);

        return data;
    }

    public static (float U0, float V0, float U1, float V1) UvRect(BlockTexture texture)
    {
        int index = (int)texture;
        int col = index % Columns;
        int row = index / Columns;

        // Half-texel inset so nearest-neighbour sampling never bleeds into a neighbouring tile.
        float u0 = (float)col / Columns + 0.5f / Width;
        float u1 = (float)(col + 1) / Columns - 0.5f / Width;
        float v0 = (float)row / Rows + 0.5f / Height;
        float v1 = (float)(row + 1) / Rows - 0.5f / Height;
        return (u0, v0, u1, v1);
    }

    private static void PaintTile(BlockTexture texture, byte[] data)
    {
        int index = (int)texture;
        int ox = (index % Columns) * TileSize;
        int oy = (index / Columns) * TileSize;
        var rng = new Random(7919 + index * 131);

        if (texture == BlockTexture.GrassBlade)
        {
            PaintGrassBlade(data, ox, oy);
            return;
        }

        if (texture is BlockTexture.FlowerRed or BlockTexture.FlowerYellow or BlockTexture.FlowerBlue)
        {
            PaintFlower(texture, data, ox, oy);
            return;
        }

        for (int y = 0; y < TileSize; y++)
        {
            for (int x = 0; x < TileSize; x++)
            {
                (int r, int g, int b) = BasePixel(texture, x, y, rng);
                Put(data, ox + x, oy + y, r, g, b);
            }
        }

        if (texture == BlockTexture.GrassSide)
            PaintGrassOverhang(data, ox, oy);

        if (texture == BlockTexture.DiamondOre)
            PaintDiamonds(data, ox, oy);
    }

    private static (int R, int G, int B) BasePixel(BlockTexture texture, int x, int y, Random rng)
    {
        int n;
        switch (texture)
        {
            case BlockTexture.GrassTop:
                n = rng.Next(-16, 17);
                if (rng.Next(0, 9) == 0)
                    return (76 + n / 2, 136 + n / 2, 42 + n / 3);
                return (94 + n, 158 + n, 54 + n / 2);

            case BlockTexture.LightTile:
            {
                n = rng.Next(-8, 9);
                bool seam = y % 4 == 0 || (x + (y / 4) * 5) % 16 == 0;
                int d = seam ? -16 : 0;
                return (204 + n + d, 178 + n + d, 126 + n + d);
            }

            case BlockTexture.DarkTile:
            {
                n = rng.Next(-7, 8);
                bool seam = y % 4 == 0 || (x + (y / 4) * 7) % 16 == 0;
                int d = seam ? -14 : 0;
                return (118 + n + d, 80 + n + d, 46 + n + d);
            }

            case BlockTexture.DiamondOre:
                n = rng.Next(-12, 13);
                return (124 + n, 124 + n, 126 + n);

            case BlockTexture.WhiteWool:
                n = rng.Next(-8, 9);
                if (rng.Next(0, 7) == 0)
                    n -= 14;
                return (232 + n, 232 + n, 232 + n);

            case BlockTexture.BlackWool:
                n = rng.Next(-6, 7);
                if (rng.Next(0, 7) == 0)
                    n += 13;
                return (58 + n, 62 + n, 77 + n);

            case BlockTexture.GrassSide:
            {
                n = rng.Next(-12, 13);
                if (rng.Next(0, 8) == 0)
                    n -= 10;
                return (134 + n, 96 + n, 67 + n);
            }

            case BlockTexture.StoneSide:
            {
                n = rng.Next(-10, 11);
                int d = 0;
                if (y == 2 || y == 7 || y == 12)
                    d -= 18;
                if ((x + ((y / 5) % 2) * 8) % 16 == 0)
                    d -= 14;
                return (110 + n + d, 104 + n + d, 98 + n + d);
            }

            case BlockTexture.Solid:
                return (255, 255, 255);

            default:
                return (255, 0, 255);
        }
    }

    private static void PaintGrassOverhang(byte[] data, int ox, int oy)
    {
        for (int x = 0; x < TileSize; x++)
        {
            int greenStart = 11 + ((x * 5 + 3) % 3);
            for (int y = greenStart; y < TileSize; y++)
            {
                int n = ((x * 31 + y * 17) % 13) - 6;
                Put(data, ox + x, oy + y, 90 + n, 152 + n, 50 + n);
            }
        }
    }

    private static void PaintDiamonds(byte[] data, int ox, int oy)
    {
        ReadOnlySpan<(int X, int Y)> anchors = stackalloc (int, int)[]
        {
            (3, 3), (10, 2), (6, 8), (12, 10), (3, 12), (9, 13),
        };

        foreach (var (ax, ay) in anchors)
        {
            Diamond(data, ox, oy, ax, ay, 196, 255, 255);
            Diamond(data, ox, oy, ax + 1, ay, 96, 232, 236);
            Diamond(data, ox, oy, ax, ay + 1, 96, 232, 236);
            Diamond(data, ox, oy, ax + 1, ay + 1, 58, 170, 184);
        }
    }

    private static void Diamond(byte[] data, int ox, int oy, int x, int y, int r, int g, int b)
    {
        if (x < 0 || y < 0 || x >= TileSize || y >= TileSize)
            return;

        Put(data, ox + x, oy + y, r, g, b);
    }

    /// <summary>Writes one opaque pixel inside a 16x16 tile (x/y are tile-local, y=0 is the bottom).</summary>
    private static void TilePixel(byte[] data, int ox, int oy, int x, int y, int r, int g, int b)
    {
        if (x < 0 || y < 0 || x >= TileSize || y >= TileSize)
            return;
        Put(data, ox + x, oy + y, r, g, b);
    }

    /// <summary>Cut-out tuft of grass blades growing upwards from the bottom of the tile.</summary>
    private static void PaintGrassBlade(byte[] data, int ox, int oy)
    {
        (int X, int Height, int Lean, int Shade)[] blades =
        {
            (2, 8, 0, 0),
            (4, 12, 1, 1),
            (6, 9, 0, 2),
            (8, 15, -1, 1),
            (10, 11, 1, 0),
            (12, 13, 0, 2),
            (14, 8, -1, 1),
        };

        foreach (var (bx, height, lean, shade) in blades)
        {
            for (int y = 0; y < height; y++)
            {
                float t = height > 1 ? (float)y / (height - 1) : 0f;
                int x = bx + (y * lean) / 5;
                (int r, int g, int b) = shade switch
                {
                    0 => ((int)(52 + 44 * t), (int)(112 + 54 * t), (int)(36 + 22 * t)),
                    2 => ((int)(82 + 66 * t), (int)(146 + 62 * t), (int)(48 + 34 * t)),
                    _ => ((int)(64 + 52 * t), (int)(128 + 58 * t), (int)(42 + 26 * t)),
                };
                TilePixel(data, ox, oy, x, y, r, g, b);

                // Thicker base so the tuft reads as rooted in the ground.
                if (y < 2)
                    TilePixel(data, ox, oy, x + 1, y, r - 10, g - 14, b - 6);
            }
        }
    }

    /// <summary>Cut-out pixel flower: green stem + leaves and a coloured petal head.</summary>
    private static void PaintFlower(BlockTexture texture, byte[] data, int ox, int oy)
    {
        // Stem (bottom to the head) and two small leaves.
        int stemTop = texture == BlockTexture.FlowerRed ? 10 : 8;
        for (int y = 0; y < stemTop; y++)
        {
            int c = y % 3 == 0 ? -14 : 0;
            TilePixel(data, ox, oy, 7, y, 62 + c, 132 + c, 44 + c / 2);
        }
        TilePixel(data, ox, oy, 5, 4, 84, 158, 52);
        TilePixel(data, ox, oy, 6, 4, 68, 140, 46);
        TilePixel(data, ox, oy, 9, 5, 84, 158, 52);
        TilePixel(data, ox, oy, 10, 5, 68, 140, 46);
        TilePixel(data, ox, oy, 9, 4, 96, 170, 58);

        void Petal(int x, int y, int r, int g, int b) => TilePixel(data, ox, oy, x, y, r, g, b);

        if (texture == BlockTexture.FlowerRed)
        {
            // Poppy: red petals with a dark eye.
            int[] rows = { -2, -1, 0, 1, 2 };
            foreach (int dy in rows)
            {
                int half = dy == 1 || dy == -1 ? 3 : 2;
                for (int dx = -half; dx <= half; dx++)
                {
                    if ((dy == 1 || dy == -1) && Math.Abs(dx) == 3) continue;
                    bool bright = dy == 1 && dx <= 0;
                    bool dark = dy == -1 || dx == half;
                    Petal(7 + dx, 11 + dy,
                        bright ? 255 : dark ? 176 : 232,
                        bright ? 96 : dark ? 34 : 48,
                        bright ? 84 : dark ? 44 : 54);
                }
            }
            Petal(7, 11, 62, 22, 30);
            Petal(8, 11, 62, 22, 30);
            Petal(7, 12, 84, 30, 34);
            Petal(6, 13, 255, 140, 120);
        }
        else if (texture == BlockTexture.FlowerYellow)
        {
            // Dandelion: sunny yellow cluster.
            for (int dy = -2; dy <= 2; dy++)
            {
                int half = Math.Abs(dy) == 2 ? 2 : 3;
                for (int dx = -half; dx <= half; dx++)
                {
                    if (Math.Abs(dy) == 2 && Math.Abs(dx) == 2) continue;
                    bool bright = dy >= 1 && dx <= 0;
                    bool dark = dy <= -1 || dx == half;
                    Petal(7 + dx, 10 + dy,
                        bright ? 255 : dark ? 206 : 246,
                        bright ? 236 : dark ? 158 : 204,
                        bright ? 96 : dark ? 34 : 62);
                }
            }
            Petal(7, 10, 214, 150, 32);
            Petal(8, 10, 214, 150, 32);
            Petal(6, 11, 255, 246, 150);
        }
        else
        {
            // Cornflower: blue petals around a pale centre.
            (int Dx, int Dy, int S)[] petals =
            {
                (0, 2, 2), (-1, 2, 1), (1, 2, 1),
                (-2, 1, 1), (2, 1, 1), (-3, 0, 0), (3, 0, 0),
                (-2, -1, 1), (2, -1, 1), (-1, -2, 1), (1, -2, 1), (0, -3, 0),
                (-1, 0, 1), (1, 0, 1), (0, 1, 2), (0, 0, 3), (-1, 1, 2), (1, 1, 2),
            };
            foreach (var (dx, dy, s) in petals)
            {
                (int r, int g, int b) = s switch
                {
                    0 => (52, 78, 186),
                    1 => (82, 122, 236),
                    2 => (134, 174, 255),
                    _ => (226, 240, 255),
                };
                Petal(8 + dx, 11 + dy, r, g, b);
            }
        }
    }

    private static void Put(byte[] data, int x, int y, int r, int g, int b)
    {
        int i = (y * Width + x) * 4;
        data[i] = (byte)Math.Clamp(r, 0, 255);
        data[i + 1] = (byte)Math.Clamp(g, 0, 255);
        data[i + 2] = (byte)Math.Clamp(b, 0, 255);
        data[i + 3] = 255;
    }
}
