namespace Chessington.Client;

internal readonly record struct UiRect(float X, float Y, float W, float H)
{
    public bool Contains(float px, float py) => px >= X && px <= X + W && py >= Y && py <= Y + H;
}

/// <summary>Shared menu geometry used by both the menu renderer and the mouse hit-testing in Program.</summary>
internal static class MenuLayoutInfo
{
    public static (UiRect HostButton, UiRect JoinButton, UiRect HostField, UiRect PortField) Compute(float w, float h)
    {
        float s = h / 800f;
        float fx = w * 0.5f - 246f * s;
        float fy = h * 0.30f;
        float fh = 52f * s;
        var hostField = new UiRect(fx, fy, 360f * s, fh);
        var portField = new UiRect(fx + 372f * s, fy, 120f * s, fh);

        float bw = 480f * s;
        float bh = 66f * s;
        float bx = (w - bw) * 0.5f;
        float by = h * 0.44f;
        var hostButton = new UiRect(bx, by, bw, bh);
        var joinButton = new UiRect(bx, by + bh + 18f * s, bw, bh);
        return (hostButton, joinButton, hostField, portField);
    }

    public static UiRect StatsBackButton(float w, float h)
    {
        float s = h / 800f;
        float bw = 380f * s;
        float bh = 60f * s;
        return new UiRect((w - bw) * 0.5f, h * 0.80f, bw, bh);
    }
}
