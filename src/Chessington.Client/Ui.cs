namespace Chessington.Client;

internal readonly record struct UiRect(float X, float Y, float W, float H)
{
    public bool Contains(float px, float py) => px >= X && px <= X + W && py >= Y && py <= Y + H;
}

/// <summary>Shared menu geometry used by both the menu renderers and the mouse hit-testing in Program.</summary>
internal static class MenuLayout
{
    public const int SettingsRowCount = 5;

    public static (UiRect Multiplayer, UiRect SinglePlayer, UiRect Settings) MainMenu(float w, float h)
    {
        float s = h / 800f;
        float bw = 420f * s;
        float bh = 64f * s;
        float gap = 18f * s;
        float x = (w - bw) * 0.5f;
        float y = h * 0.30f;
        return (
            new UiRect(x, y, bw, bh),
            new UiRect(x, y + bh + gap, bw, bh),
            new UiRect(x, y + (bh + gap) * 2f, bw, bh));
    }

    private static UiRect BackButton(float w, float h)
    {
        float s = h / 800f;
        return new UiRect(w * 0.5f - 360f * s + 24f * s, h * 0.06f + 24f * s, 120f * s, 42f * s);
    }

    public static (UiRect Back, UiRect IpField, UiRect PortField, UiRect HostButton, UiRect JoinButton) Multiplayer(float w, float h)
    {
        float s = h / 800f;
        var back = BackButton(w, h);
        float fw = 440f * s;
        float fh = 56f * s;
        float fx = w * 0.5f - fw * 0.5f;
        var ip = new UiRect(fx, h * 0.30f, fw, fh);
        var port = new UiRect(fx, ip.Y + fh + 46f * s, 220f * s, fh);
        float bw = 210f * s;
        float bh = 60f * s;
        float gap = 20f * s;
        float by = h * 0.57f;
        var host = new UiRect(w * 0.5f - bw - gap * 0.5f, by, bw, bh);
        var join = new UiRect(w * 0.5f + gap * 0.5f, by, bw, bh);
        return (back, ip, port, host, join);
    }

    public static (UiRect Back, UiRect[] Levels, UiRect Start) SinglePlayer(float w, float h)
    {
        float s = h / 800f;
        var back = BackButton(w, h);
        float bw = 150f * s;
        float bh = 60f * s;
        float gap = 15f * s;
        float total = bw * 3f + gap * 2f;
        float x = w * 0.5f - total * 0.5f;
        float y = h * 0.37f;
        var levels = new[]
        {
            new UiRect(x, y, bw, bh),
            new UiRect(x + bw + gap, y, bw, bh),
            new UiRect(x + (bw + gap) * 2f, y, bw, bh),
        };
        float sw = 300f * s;
        float sh = 64f * s;
        var start = new UiRect((w - sw) * 0.5f, h * 0.64f, sw, sh);
        return (back, levels, start);
    }

    public static (UiRect Back, UiRect[] Rows, float Header1Y, float Header2Y, UiRect BackToMenu) Settings(float w, float h)
    {
        float s = h / 800f;
        var back = BackButton(w, h);
        float rw = 640f * s;
        float rh = 32f * s;
        float step = 38f * s;
        float x = w * 0.5f - rw * 0.5f;

        var rows = new UiRect[SettingsRowCount];
        float y0 = h * 0.26f;
        rows[0] = new UiRect(x, y0, rw, rh);
        rows[1] = new UiRect(x, y0 + step, rw, rh);
        rows[2] = new UiRect(x, y0 + step * 2f, rw, rh);

        // Controls block starts below the Display rows (Leave a gap for the "CONTROLS" header).
        float controlsY = y0 + step * 2f + rh + 46f * s;
        rows[3] = new UiRect(x, controlsY, rw, rh);
        rows[4] = new UiRect(x, controlsY + step, rw, rh);

        float header1Y = y0 - 34f * s;
        float header2Y = controlsY - 34f * s;

        float bw = 300f * s;
        float bh = 56f * s;
        var backToMenu = new UiRect((w - bw) * 0.5f, h * 0.68f, bw, bh);
        return (back, rows, header1Y, header2Y, backToMenu);
    }

    public static UiRect StatsBackButton(float w, float h)
    {
        float s = h / 800f;
        float bw = 380f * s;
        float bh = 60f * s;
        return new UiRect((w - bw) * 0.5f, h * 0.80f, bw, bh);
    }
}
