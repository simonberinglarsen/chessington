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

        for (int i = 0; i < Columns * Rows; i++)
            PaintTile((BlockTexture)i, data);

        for (int i = 3; i < data.Length; i += 4)
            data[i] = 255;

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
                    n += 9;
                return (44 + n, 44 + n, 49 + n);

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

    private static void Put(byte[] data, int x, int y, int r, int g, int b)
    {
        int i = (y * Width + x) * 4;
        data[i] = (byte)Math.Clamp(r, 0, 255);
        data[i + 1] = (byte)Math.Clamp(g, 0, 255);
        data[i + 2] = (byte)Math.Clamp(b, 0, 255);
        data[i + 3] = 255;
    }
}
