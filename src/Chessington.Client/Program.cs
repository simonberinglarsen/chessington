using System.Diagnostics;
using System.Numerics;
using Chessington.Bot;
using Chessington.Core;
using Chessington.Server;
using Chessington.Server.Net;
using Silk.NET.Input;
using Silk.NET.Maths;
using Silk.NET.Windowing;

namespace Chessington.Client;

internal static class Program
{
    private const float BuyFlashDuration = 0.28f;
    private const int HotbarSlots = 5;

    private static readonly PieceKind[] HotbarKinds =
    {
        PieceKind.Pawn,
        PieceKind.Knight,
        PieceKind.Bishop,
        PieceKind.Rook,
        PieceKind.Queen,
    };

    private static List<TeamStats> MakeDemoStats() => new()
    {
        new TeamStats { Team = Team.White, Minerals = 4, Mined = 15, Bought = 6, Lost = 2, Remaining = 6 },
        new TeamStats { Team = Team.Black, Minerals = 1, Mined = 9, Bought = 4, Lost = 7, Remaining = 0 },
    };

    private enum Screen
    {
        Main,
        Multiplayer,
        SinglePlayer,
        Settings,
        Connecting,
        Playing,
    }

    private static bool IsMenuScreen(Screen s) => s is Screen.Main or Screen.Multiplayer or Screen.SinglePlayer or Screen.Settings;

    private static BotDifficulty ParseCpuLevel(string s) => s.ToLowerInvariant() switch
    {
        "easy" or "e" => BotDifficulty.Easy,
        "hard" or "h" => BotDifficulty.Hard,
        _ => BotDifficulty.Normal,
    };

    private static Screen ParseScreenArg(string s) => s.ToLowerInvariant() switch
    {
        "multiplayer" or "mp" => Screen.Multiplayer,
        "singleplayer" or "single" or "sp" => Screen.SinglePlayer,
        "settings" => Screen.Settings,
        _ => Screen.Main,
    };

    private static int WrapIndex(int index, int count) => ((index % count) + count) % count;

    private static string SettingsRowName(int row) => row switch
    {
        0 => "Fullscreen",
        1 => "VSync",
        2 => "WindowSize",
        3 => "MouseSensitivity",
        4 => "FovDegrees",
        _ => "Unknown",
    };

    private static int Main(string[] args)
    {
        ClientLog.Init();
        string? shotPath = null;
        bool demoPieces = false;
        bool fxDemo = false;
        bool forceMenu = false;
        bool statsDemo = false;
        bool hostRequested = false;
        bool cpuRequested = false;
        BotDifficulty? cpuDifficultyArg = null;
        string? screenArg = null;
        string? connectArg = null;
        string hostInput = "127.0.0.1";
        string portInput = "25000";
        float[]? cam = null;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--shot" when i + 1 < args.Length:
                    shotPath = args[++i];
                    break;
                case "--demo":
                    demoPieces = true;
                    break;
                case "--fx":
                    fxDemo = true;
                    break;
                case "--menu":
                    forceMenu = true;
                    break;
                case "--stats":
                    statsDemo = true;
                    break;
                case "--host":
                    hostRequested = true;
                    break;
                case "--cpu":
                    cpuRequested = true;
                    break;
                case "--cpu-level" when i + 1 < args.Length:
                    cpuDifficultyArg = ParseCpuLevel(args[++i]);
                    break;
                case "--screen" when i + 1 < args.Length:
                    screenArg = args[++i];
                    break;
                case "--connect" when i + 1 < args.Length:
                    connectArg = args[++i];
                    break;
                case "--port" when i + 1 < args.Length:
                    portInput = args[++i];
                    break;
                case "--cam" when i + 4 < args.Length:
                {
                    var values = new float[4];
                    bool ok = true;
                    for (int k = 0; k < 4; k++)
                    {
                        ok &= float.TryParse(args[i + 1 + k], System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out values[k]);
                    }

                    if (ok)
                        cam = values;
                    i += 4;
                    break;
                }
            }
        }

        GameSettings settings = shotPath is not null ? new GameSettings() : GameSettings.Load();
        BotDifficulty cpuDifficulty = cpuDifficultyArg ?? ParseCpuLevel(settings.CpuLevel);
        settings.CpuLevel = cpuDifficulty.ToString();

        bool menuShot = shotPath is not null && forceMenu;
        bool devPreview = !forceMenu && connectArg is null && !hostRequested && !cpuRequested
            && (shotPath is not null || demoPieces || fxDemo || statsDemo || cam is not null);

        var options = WindowOptions.Default;
        options.Size = new Vector2D<int>(settings.WindowWidth, settings.WindowHeight);
        options.Title = "Chessington";
        options.VSync = settings.VSync;
        options.API = new GraphicsAPI(
            ContextAPI.OpenGL,
            ContextProfile.Core,
            ContextFlags.ForwardCompatible,
            new APIVersion(3, 3));
        options.PreferredDepthBufferBits = 24;

        ClientLog.Write($"[startup] WindowOptions size={options.Size.X}x{options.Size.Y} vsync={options.VSync} api={options.API.API} {options.API.Version} profile={options.API.Profile} depthBits={options.PreferredDepthBufferBits}");
        ClientLog.Write($"[startup] settings: fullscreen={settings.Fullscreen} vsync={settings.VSync} size={settings.WindowWidth}x{settings.WindowHeight} sens={settings.MouseSensitivity} fov={settings.FovDegrees} cpu={settings.CpuLevel} cpuArg={cpuDifficultyArg?.ToString() ?? "null"} screenArg={screenArg ?? "null"} shotPath={shotPath ?? "null"} forceMenu={forceMenu}");

        using IWindow window = Window.Create(options);

        string WinSnap()
        {
            try
            {
                return $"pos={window.Position.X},{window.Position.Y} size={window.Size.X}x{window.Size.Y} fb={window.FramebufferSize.X}x{window.FramebufferSize.Y} state={window.WindowState} border={window.WindowBorder} top={window.TopMost} vsync={window.VSync}";
            }
            catch (Exception ex)
            {
                return $"<snapshot failed: {ex.GetType().Name}: {ex.Message}>";
            }
        }

        void LogMonitors(string when)
        {
            try
            {
                int i = 0;
                foreach (IMonitor m in Silk.NET.Windowing.Monitor.GetMonitors(window))
                {
                    Vector2D<int>? res = m.VideoMode.Resolution;
                    ClientLog.Write($"[monitor:{when}] #{i++} name='{m.Name}' index={m.Index} bounds=({m.Bounds.Origin.X},{m.Bounds.Origin.Y}) {m.Bounds.Size.X}x{m.Bounds.Size.Y} video={res?.X}x{res?.Y}@{m.VideoMode.RefreshRate}Hz gamma={m.Gamma}");
                    try
                    {
                        var modes = new List<string>();
                        foreach (VideoMode mode in m.GetAllVideoModes())
                        {
                            Vector2D<int>? r = mode.Resolution;
                            modes.Add($"{r?.X}x{r?.Y}@{mode.RefreshRate}");
                        }

                        ClientLog.Write($"[monitor:{when}] #{i - 1} videoModes({modes.Count}): {string.Join(", ", modes)}");
                    }
                    catch (Exception ex)
                    {
                        ClientLog.Write($"[monitor:{when}] #{i - 1} videoModes query failed: {ex.GetType().Name}: {ex.Message}");
                    }
                }

                IMonitor main = Silk.NET.Windowing.Monitor.GetMainMonitor(window);
                Vector2D<int>? mainRes = main.VideoMode.Resolution;
                ClientLog.Write($"[monitor:{when}] main name='{main.Name}' bounds=({main.Bounds.Origin.X},{main.Bounds.Origin.Y}) {main.Bounds.Size.X}x{main.Bounds.Size.Y} video={mainRes?.X}x{mainRes?.Y}@{main.VideoMode.RefreshRate}Hz");
            }
            catch (Exception ex)
            {
                ClientLog.Write($"[monitor:{when}] failed: {ex.GetType().Name}: {ex.Message}");
            }
        }

        ClientLog.Write("[startup] window created (native window is not initialized until Load; snapshot is taken in Load)");

        var renderer = new VoxelRenderer();
        var player = new PlayerController();
        player.LookSensitivity = (float)settings.MouseSensitivity;
        player.SetFovDegrees(settings.FovDegrees);
        var particles = new ParticleSystem();
        var viewWorld = new World();
        var viewValidator = new GameServer(viewWorld, 0);

        Screen screen = forceMenu && screenArg is not null ? ParseScreenArg(screenArg) : Screen.Main;
        IInputContext? input = null;
        IKeyboard? keyboard = null;
        IMouse? mouse = null;
        bool mouseCaptured = false;
        bool hasLastMouse = false;
        Vector2 lastMouse = default;

        // Networking / match state.
        NetworkServer? hostServer = null;
        NetworkClient? netClient = null;
        BotClient? cpuBot = null;
        int cpuStartPort = -1;
        Task<NetworkClient?>? connectTask = null;
        string connectError = "";
        Team myTeam = Team.White;
        bool haveTeam = false;
        bool haveSnapshot = false;
        bool waiting = true;
        double countdown = 0;
        Team? winner = null;
        float goFlashTimer = 0f;
        int snapWhiteMinerals = 0;
        int snapBlackMinerals = 0;
        double matchSeconds = 0;
        List<TeamStats>? lastStats = null;
        bool backHovered = false;
        bool demoBought = false;
        bool fxSpawned = false;
        int stableFrames = 0;
        int menuFrames = 0;

        // Menu state.
        int focusedField = 0;
        string status = "";
        bool statusIsError = false;
        int hoverButton = -1;
        int mainSelected = 0;
        int settingsRow = 0;
        int hoverRow = -1;
        bool connectWasCpu = false;
        long lastF11DownTicks = 0;
        Vector2D<int> windowedPosition = default;
        bool hasWindowedPosition = false;
        bool pendingRendererReinit = false;

        // Diagnostic frame logging state (see ClientLog / window-debug.log).
        long frameNumber = 0;
        int logFramesRemaining = 0;
        long renderLastFrameTicks = 0;
        long heartbeatStartTicks = 0;
        int heartbeatFrames = 0;
        double heartbeatMaxGapMs = 0;

        // Interaction / HUD state.
        Piece? selectedPiece = null;
        WorldHit hover = default;
        int selectedSlot = 0;
        float buyFlashTimer = 0f;
        int buyFlashSlot = -1;
        bool buyFlashSuccess = false;

        void SetMouseCaptured(bool captured)
        {
            mouseCaptured = captured;
            hasLastMouse = false;
            if (mouse is not null)
                mouse.Cursor.CursorMode = captured ? CursorMode.Disabled : CursorMode.Normal;
        }

        Vector2 ToFramebuffer(IMouse m)
        {
            var fb = window.FramebufferSize;
            var ws = window.Size;
            float sx = ws.X > 0 ? (float)fb.X / ws.X : 1f;
            float sy = ws.Y > 0 ? (float)fb.Y / ws.Y : 1f;
            Vector2 p = m.Position;
            return new Vector2(p.X * sx, p.Y * sy);
        }

        void ResetMatchState()
        {
            viewWorld.ClearPieces();
            viewWorld.ClearMinerals();
            selectedPiece = null;
            particles.Reset();
            haveSnapshot = false;
            haveTeam = false;
            waiting = true;
            countdown = 0;
            winner = null;
            goFlashTimer = 0f;
            snapWhiteMinerals = 0;
            snapBlackMinerals = 0;
            matchSeconds = 0;
            lastStats = null;
            backHovered = false;
            demoBought = false;
            fxSpawned = false;
            stableFrames = 0;
            buyFlashTimer = 0f;
        }

        void StopCpu()
        {
            if (cpuBot is not null)
            {
                cpuBot.Dispose();
                cpuBot = null;
            }

            cpuStartPort = -1;
        }

        void StartCpuClient(int port)
        {
            StopCpu();
            var bot = new BotClient();
            cpuBot = bot;
            BotOptions botOptions = BotOptions.ForDifficulty(cpuDifficulty, seed: Environment.TickCount);
            Console.WriteLine($"[cpu] joining as Black | level {cpuDifficulty} | opening {botOptions.Opening}");
            _ = Task.Run(async () =>
            {
                try
                {
                    await bot.RunAsync("127.0.0.1", port, botOptions).ConfigureAwait(false);
                }
                catch
                {
                    // CPU connection is torn down on ReturnToMenu / disconnect.
                }
            });
        }

        void SetCpuDifficulty(BotDifficulty difficulty)
        {
            cpuDifficulty = difficulty;
            settings.CpuLevel = difficulty.ToString();
            settings.Save();
        }

        void CycleCpuDifficulty(int direction)
        {
            SetCpuDifficulty((BotDifficulty)WrapIndex((int)cpuDifficulty + direction, 3));
        }

        // Pick a resolution the target monitor actually supports. Prefer the current video mode
        // (the laptop screen's native/active mode), otherwise the largest mode reported by the
        // monitor, and only fall back to the work-area size if the mode list is unavailable.
        static (int W, int H) PickSupportedFullscreenResolution(IMonitor monitor)
        {
            Vector2D<int>? current = monitor.VideoMode.Resolution;
            if (current.HasValue && current.Value.X > 0 && current.Value.Y > 0)
                return (current.Value.X, current.Value.Y);

            try
            {
                Vector2D<int> best = default;
                int bestArea = 0;
                foreach (VideoMode mode in monitor.GetAllVideoModes())
                {
                    Vector2D<int>? r = mode.Resolution;
                    if (!r.HasValue || r.Value.X <= 0 || r.Value.Y <= 0)
                        continue;
                    int area = r.Value.X * r.Value.Y;
                    if (area > bestArea)
                    {
                        best = r.Value;
                        bestArea = area;
                    }
                }

                if (bestArea > 0)
                {
                    ClientLog.Write($"[fullscreen] monitor '{monitor.Name}' current mode unavailable; using largest supported mode {best.X}x{best.Y}");
                    return (best.X, best.Y);
                }
            }
            catch (Exception ex)
            {
                ClientLog.Write($"[fullscreen] monitor '{monitor.Name}' mode query failed: {ex.GetType().Name}: {ex.Message}; using bounds");
            }

            Vector2D<int> bounds = monitor.Bounds.Size;
            return bounds.X > 0 && bounds.Y > 0 ? (bounds.X, bounds.Y) : (1280, 800);
        }

        // Monitor.Bounds is the work area on Windows (taskbar excluded); the full video-mode
        // resolution is what a borderless fullscreen window has to cover.
        static (int X, int Y, int W, int H) MonitorFullBounds(IMonitor monitor)
        {
            var origin = monitor.Bounds.Origin;
            (int w, int h) = PickSupportedFullscreenResolution(monitor);
            return (origin.X, origin.Y, w, h);
        }

        (int X, int Y, int W, int H) GetTargetMonitorBounds()
        {
            try
            {
                Vector2D<int> pos = window.Position;
                Vector2D<int> size = window.Size;
                int cx = pos.X + size.X / 2;
                int cy = pos.Y + size.Y / 2;
                ClientLog.Write($"[fullscreen] GetTargetMonitorBounds: window pos={pos.X},{pos.Y} size={size.X}x{size.Y} centre={cx},{cy}");

                int i = 0;
                foreach (IMonitor monitor in Silk.NET.Windowing.Monitor.GetMonitors(window))
                {
                    var bounds = monitor.Bounds;
                    bool contains = cx >= bounds.Origin.X && cx < bounds.Origin.X + bounds.Size.X
                        && cy >= bounds.Origin.Y && cy < bounds.Origin.Y + bounds.Size.Y;
                    ClientLog.Write($"[fullscreen]   candidate #{i++} bounds=({bounds.Origin.X},{bounds.Origin.Y}) {bounds.Size.X}x{bounds.Size.Y} containsCentre={contains}");
                    if (contains)
                        return MonitorFullBounds(monitor);
                }

                IMonitor main = Silk.NET.Windowing.Monitor.GetMainMonitor(window);
                ClientLog.Write($"[fullscreen]   no monitor contained the centre; falling back to main '{main.Name}'");
                return MonitorFullBounds(main);
            }
            catch (Exception ex)
            {
                ClientLog.Write($"[fullscreen] GetTargetMonitorBounds FAILED: {ex.GetType().Name}: {ex.Message}; fallback to window size");
                return (0, 0, window.Size.X, window.Size.Y);
            }
        }

        void ApplyFullscreen()
        {
            // Manual borderless fullscreen: an undecorated normal window stretched over the whole
            // monitor. WindowState.Fullscreen goes through glfwSetWindowMonitor (exclusive-style
            // monitor path), which on some Windows setups starts blinking/cycling the display a
            // few seconds after switching. A borderless window never touches the monitor mode.
            long startTicks = Stopwatch.GetTimestamp();
            double Ms() => (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;

            void Step(string what)
            {
                ClientLog.Write($"[fullscreen]   {what} -> +{Ms():0.0}ms | {WinSnap()}");
            }

            ClientLog.Write($"[fullscreen] ApplyFullscreen START settings.Fullscreen={settings.Fullscreen} hasWindowedPosition={hasWindowedPosition} windowedPosition={windowedPosition.X},{windowedPosition.Y} | {WinSnap()}");
            try
            {
                bool stateMode = Environment.GetEnvironmentVariable("CHESSINGTON_FS_MODE") == "state";
                if (stateMode)
                    ClientLog.Write("[fullscreen]   mode=WindowState.Fullscreen (GLFW monitor path, experimental)");
                else
                    ClientLog.Write("[fullscreen]   mode=manual borderless window");

                if (settings.Fullscreen && stateMode)
                {
                    if (!hasWindowedPosition)
                    {
                        windowedPosition = window.Position;
                        hasWindowedPosition = true;
                        ClientLog.Write($"[fullscreen]   saved windowed position {windowedPosition.X},{windowedPosition.Y}");
                    }

                    window.WindowState = WindowState.Fullscreen;
                    Step("set WindowState=Fullscreen");
                }
                else if (!settings.Fullscreen && stateMode)
                {
                    window.WindowState = WindowState.Normal;
                    Step("set WindowState=Normal");
                    window.WindowBorder = WindowBorder.Resizable;
                    Step("set WindowBorder=Resizable");
                    window.TopMost = false;
                    Step("set TopMost=false");
                    if (hasWindowedPosition)
                    {
                        window.Position = windowedPosition;
                        Step($"restore Position={windowedPosition.X},{windowedPosition.Y}");
                    }

                    window.Size = new Vector2D<int>(settings.WindowWidth, settings.WindowHeight);
                    Step($"restore Size={settings.WindowWidth}x{settings.WindowHeight}");
                    hasWindowedPosition = false;
                }
                else if (settings.Fullscreen)
                {
                    if (!hasWindowedPosition)
                    {
                        windowedPosition = window.Position;
                        hasWindowedPosition = true;
                        ClientLog.Write($"[fullscreen]   saved windowed position {windowedPosition.X},{windowedPosition.Y}");
                    }

                    (int mx, int my, int mw, int mh) = GetTargetMonitorBounds();
                    // Diagnostic override for resolution experiments: CHESSINGTON_FS_SIZE=WxH
                    string? sizeOverride = Environment.GetEnvironmentVariable("CHESSINGTON_FS_SIZE");
                    if (!string.IsNullOrEmpty(sizeOverride))
                    {
                        string[] parts = sizeOverride.Split('x', 'X');
                        if (parts.Length == 2 && int.TryParse(parts[0], out int ow) && int.TryParse(parts[1], out int oh) && ow > 0 && oh > 0)
                        {
                            mw = ow;
                            mh = oh;
                            ClientLog.Write($"[fullscreen]   SIZE OVERRIDE active: {mw}x{mh}");
                        }
                    }

                    // On Intel UHD drivers a borderless window sized exactly to the monitor's
                    // supported video-mode resolution can stall for seconds per frame. Extending
                    // 1 px past the right/bottom edge still covers the entire screen and keeps
                    // frame pacing normal.
                    bool hasExplicitSize = !string.IsNullOrEmpty(sizeOverride);
                    int targetW = hasExplicitSize ? mw : mw + 1;
                    int targetH = hasExplicitSize ? mh : mh + 1;
                    ClientLog.Write($"[fullscreen]   target monitor rect=({mx},{my}) {targetW}x{targetH} (supported={mw}x{mh}, oversize={(hasExplicitSize ? 0 : 1)})");

                    window.WindowState = WindowState.Normal;
                    Step("set WindowState=Normal");
                    window.WindowBorder = WindowBorder.Hidden;
                    Step("set WindowBorder=Hidden");
                    window.TopMost = true;
                    Step("set TopMost=true");
                    window.Position = new Vector2D<int>(mx, my);
                    Step($"set Position={mx},{my}");
                    window.Size = new Vector2D<int>(targetW, targetH);
                    Step($"set Size={targetW}x{targetH}");
                }
                else
                {
                    window.TopMost = false;
                    Step("set TopMost=false");
                    window.WindowState = WindowState.Normal;
                    Step("set WindowState=Normal");
                    window.WindowBorder = WindowBorder.Resizable;
                    Step("set WindowBorder=Resizable");
                    if (hasWindowedPosition)
                    {
                        window.Position = windowedPosition;
                        Step($"restore Position={windowedPosition.X},{windowedPosition.Y}");
                    }

                    window.Size = new Vector2D<int>(settings.WindowWidth, settings.WindowHeight);
                    Step($"restore Size={settings.WindowWidth}x{settings.WindowHeight}");
                    hasWindowedPosition = false;
                }

                // Re-assert the cursor mode after the window mode switch.
                SetMouseCaptured(mouseCaptured);
                Step("SetMouseCaptured");

                // The framebuffer resolution changed; rebuild OpenGL resources on the next frame
                // once the native window has settled at its new size.
                pendingRendererReinit = true;
            }
            catch (Exception ex)
            {
                ClientLog.Write($"[fullscreen] ApplyFullscreen EXCEPTION after {Ms():0.0}ms: {ex.GetType().Name}: {ex.Message}");
            }

            logFramesRemaining = Math.Max(logFramesRemaining, 120);
            ClientLog.Write($"[fullscreen] ApplyFullscreen DONE in {Ms():0.0}ms | {WinSnap()}");
        }

        void ToggleFullscreen()
        {
            long startTicks = Stopwatch.GetTimestamp();
            ClientLog.Write($"[fullscreen] ToggleFullscreen REQUESTED: settings.Fullscreen {settings.Fullscreen} -> {!settings.Fullscreen} | {WinSnap()}");
            settings.Fullscreen = !settings.Fullscreen;
            ApplyFullscreen();
            settings.Save();
            double ms = (Stopwatch.GetTimestamp() - startTicks) * 1000.0 / Stopwatch.Frequency;
            ClientLog.Write($"[fullscreen] ToggleFullscreen FINISHED in {ms:0.0}ms | {WinSnap()}");
        }

        void ToggleVsync()
        {
            ClientLog.Write($"[settings] ToggleVsync before: settings.VSync={settings.VSync} | {WinSnap()}");
            settings.VSync = !settings.VSync;
            window.VSync = settings.VSync;
            ClientLog.Write($"[settings] ToggleVsync after window.VSync={settings.VSync}: | {WinSnap()}");
            settings.Save();
        }

        void ChangeSetting(int row, int direction)
        {
            ClientLog.Write($"[settings] ChangeSetting row={row} ({SettingsRowName(row)}) dir={direction} | {WinSnap()}");
            switch (row)
            {
                case 0:
                    ToggleFullscreen();
                    break;
                case 1:
                    ToggleVsync();
                    break;
                case 2:
                {
                    int idx = 0;
                    for (int i = 0; i < GameSettings.WindowSizes.Length; i++)
                    {
                        if (GameSettings.WindowSizes[i].W == settings.WindowWidth && GameSettings.WindowSizes[i].H == settings.WindowHeight)
                            idx = i;
                    }

                    idx = WrapIndex(idx + direction, GameSettings.WindowSizes.Length);
                    ClientLog.Write($"[settings] WindowSize {settings.WindowWidth}x{settings.WindowHeight} -> {GameSettings.WindowSizes[idx].W}x{GameSettings.WindowSizes[idx].H} fullscreen={settings.Fullscreen}");
                    settings.WindowWidth = GameSettings.WindowSizes[idx].W;
                    settings.WindowHeight = GameSettings.WindowSizes[idx].H;
                    if (!settings.Fullscreen)
                    {
                        window.Size = new Vector2D<int>(settings.WindowWidth, settings.WindowHeight);
                        ClientLog.Write($"[settings] after window.Size set | {WinSnap()}");
                    }

                    settings.Save();
                    break;
                }
                case 3:
                {
                    int idx = GameSettings.NearestIndex(GameSettings.SensitivitySteps, settings.MouseSensitivity);
                    idx = WrapIndex(idx + direction, GameSettings.SensitivitySteps.Length);
                    ClientLog.Write($"[settings] MouseSensitivity {settings.MouseSensitivity} -> {GameSettings.SensitivitySteps[idx]}");
                    settings.MouseSensitivity = GameSettings.SensitivitySteps[idx];
                    player.LookSensitivity = (float)settings.MouseSensitivity;
                    settings.Save();
                    break;
                }
                case 4:
                {
                    int idx = GameSettings.NearestIndex(GameSettings.FovSteps, settings.FovDegrees);
                    idx = WrapIndex(idx + direction, GameSettings.FovSteps.Length);
                    ClientLog.Write($"[settings] FovDegrees {settings.FovDegrees} -> {GameSettings.FovSteps[idx]}");
                    settings.FovDegrees = GameSettings.FovSteps[idx];
                    player.SetFovDegrees(settings.FovDegrees);
                    settings.Save();
                    break;
                }
            }

            ClientLog.Write($"[settings] ChangeSetting done row={row}: fullscreen={settings.Fullscreen} vsync={settings.VSync} size={settings.WindowWidth}x{settings.WindowHeight} sens={settings.MouseSensitivity} fov={settings.FovDegrees} | {WinSnap()}");
        }

        void GoMain(string? message = null)
        {
            screen = Screen.Main;
            status = message ?? "";
            statusIsError = !string.IsNullOrEmpty(message);
            focusedField = 0;
            hoverButton = -1;
            hoverRow = -1;
            menuFrames = 0;
            SetMouseCaptured(false);
        }

        void OpenMultiplayer()
        {
            screen = Screen.Multiplayer;
            status = "";
            statusIsError = false;
            focusedField = 0;
            hoverButton = -1;
            menuFrames = 0;
        }

        void OpenSinglePlayer()
        {
            screen = Screen.SinglePlayer;
            status = "";
            statusIsError = false;
            hoverButton = -1;
            menuFrames = 0;
        }

        void OpenSettings()
        {
            screen = Screen.Settings;
            status = "";
            statusIsError = false;
            settingsRow = 0;
            hoverRow = -1;
            hoverButton = -1;
            menuFrames = 0;
        }

        void StopConnections()
        {
            StopCpu();

            if (netClient is not null)
            {
                netClient.Dispose();
                netClient = null;
            }

            if (hostServer is not null)
            {
                hostServer.Dispose();
                hostServer = null;
            }

            connectTask = null;
        }

        void LeaveMatch(Screen target, string? message)
        {
            StopConnections();
            ResetMatchState();
            screen = target;
            selectedPiece = null;
            status = message ?? "";
            statusIsError = !string.IsNullOrEmpty(message);
            focusedField = 0;
            hoverButton = -1;
            hoverRow = -1;
            menuFrames = 0;
            SetMouseCaptured(false);
        }

        void StartCpuMatch()
        {
            settings.CpuLevel = cpuDifficulty.ToString();
            settings.Save();
            StartHosting(dev: false, vsCpu: true);
        }

        void BeginConnect(string host, int port)
        {
            if (netClient is not null)
            {
                netClient.Dispose();
                netClient = null;
            }

            ResetMatchState();
            screen = Screen.Connecting;
            status = $"CONNECTING TO {host}:{port}...";
            statusIsError = false;
            hoverButton = -1;
            connectError = "";
            SetMouseCaptured(false);

            connectTask = Task.Run(async () =>
            {
                try
                {
                    var c = new NetworkClient();
                    await c.ConnectAsync(host, port);
                    return (NetworkClient?)c;
                }
                catch (Exception ex)
                {
                    connectError = ex.Message;
                    return null;
                }
            });
        }

        void StartHosting(bool dev, bool vsCpu = false)
        {
            StopConnections();
            int port;
            if (dev || vsCpu)
            {
                // Dev previews and single-player pick any free loopback port.
                port = 0;
            }
            else if (!int.TryParse(portInput, out port) || port <= 0 || port > 65535)
            {
                status = "ERROR: INVALID PORT";
                statusIsError = true;
                screen = Screen.Multiplayer;
                SetMouseCaptured(false);
                return;
            }

            try
            {
                hostServer = new NetworkServer(port, dev ? 100 : Rules.StartingMinerals) { RequireBothPlayers = !dev };
                hostServer.Start();
                connectWasCpu = vsCpu;
                // The human connects first (White); the CPU joins as Black once we are in.
                if (vsCpu)
                    cpuStartPort = hostServer.Port;
                BeginConnect("127.0.0.1", hostServer.Port);
            }
            catch (Exception ex)
            {
                hostServer?.Dispose();
                hostServer = null;
                status = "ERROR: " + ex.Message.ToUpperInvariant();
                statusIsError = true;
                screen = vsCpu ? Screen.SinglePlayer : Screen.Multiplayer;
                SetMouseCaptured(false);
            }
        }

        void StartJoining()
        {
            string host = hostInput.Trim();
            if (host.Length == 0)
            {
                status = "ERROR: ENTER A SERVER HOST";
                statusIsError = true;
                return;
            }

            if (!int.TryParse(portInput, out int port) || port <= 0 || port > 65535)
            {
                status = "ERROR: INVALID PORT";
                statusIsError = true;
                return;
            }

            StopConnections();
            connectWasCpu = false;
            BeginConnect(host, port);
        }

        void AppendMenuChar(char c)
        {
            if (focusedField == 0)
            {
                if (hostInput.Length < 40)
                    hostInput += c;
            }
            else
            {
                if (portInput.Length < 5)
                    portInput += c;
            }
        }

        void HandleMenuKey(Key key)
        {
            if (screen == Screen.Main)
            {
                if (key == Key.Escape)
                {
                    window.Close();
                    return;
                }

                if (key == Key.Up || key == Key.W)
                {
                    mainSelected = WrapIndex(mainSelected - 1, 3);
                    return;
                }

                if (key == Key.Down || key == Key.S)
                {
                    mainSelected = WrapIndex(mainSelected + 1, 3);
                    return;
                }

                if (key == Key.Enter || key == Key.KeypadEnter || key == Key.Space)
                {
                    if (mainSelected == 0)
                        OpenMultiplayer();
                    else if (mainSelected == 1)
                        OpenSinglePlayer();
                    else
                        OpenSettings();
                }

                return;
            }

            if (screen == Screen.Multiplayer)
            {
                if (key == Key.Escape)
                {
                    GoMain();
                    return;
                }

                if (key == Key.Tab)
                {
                    focusedField = 1 - focusedField;
                    return;
                }

                if (key == Key.Backspace)
                {
                    if (focusedField == 0 && hostInput.Length > 0)
                        hostInput = hostInput[..^1];
                    else if (focusedField == 1 && portInput.Length > 0)
                        portInput = portInput[..^1];
                    return;
                }

                if (key == Key.Enter || key == Key.KeypadEnter)
                {
                    StartJoining();
                    return;
                }

                if (key == Key.F1)
                {
                    StartHosting(dev: false);
                    return;
                }

                int code = (int)key;
                if (focusedField == 1)
                {
                    if (code >= (int)Key.Number0 && code <= (int)Key.Number9)
                        AppendMenuChar((char)('0' + (code - (int)Key.Number0)));
                    return;
                }

                if (code >= (int)Key.Number0 && code <= (int)Key.Number9)
                    AppendMenuChar((char)('0' + (code - (int)Key.Number0)));
                else if (code >= (int)Key.A && code <= (int)Key.Z)
                    AppendMenuChar((char)('a' + (code - (int)Key.A)));
                else if (key == Key.Period)
                    AppendMenuChar('.');
                else if (key == Key.Minus)
                    AppendMenuChar('-');
                return;
            }

            if (screen == Screen.SinglePlayer)
            {
                if (key == Key.Escape)
                {
                    GoMain();
                    return;
                }

                if (key == Key.Left || key == Key.A)
                {
                    CycleCpuDifficulty(-1);
                    return;
                }

                if (key == Key.Right || key == Key.D)
                {
                    CycleCpuDifficulty(1);
                    return;
                }

                if (key == Key.Number1)
                {
                    SetCpuDifficulty(BotDifficulty.Easy);
                    return;
                }

                if (key == Key.Number2)
                {
                    SetCpuDifficulty(BotDifficulty.Normal);
                    return;
                }

                if (key == Key.Number3)
                {
                    SetCpuDifficulty(BotDifficulty.Hard);
                    return;
                }

                if (key == Key.Enter || key == Key.KeypadEnter || key == Key.Space)
                    StartCpuMatch();
                return;
            }

            if (screen == Screen.Settings)
            {
                if (key == Key.Escape)
                {
                    GoMain();
                    return;
                }

                if (key == Key.Up || key == Key.W)
                {
                    settingsRow = WrapIndex(settingsRow - 1, MenuLayout.SettingsRowCount);
                    return;
                }

                if (key == Key.Down || key == Key.S)
                {
                    settingsRow = WrapIndex(settingsRow + 1, MenuLayout.SettingsRowCount);
                    return;
                }

                if (key == Key.Left || key == Key.A)
                {
                    ChangeSetting(settingsRow, -1);
                    return;
                }

                if (key == Key.Right || key == Key.D || key == Key.Enter || key == Key.KeypadEnter || key == Key.Space)
                    ChangeSetting(settingsRow, 1);
                return;
            }
        }

        bool CanCommand() => haveTeam && haveSnapshot && !waiting && countdown <= 0 && winner is null;

        void HandleClick()
        {
            if (netClient is null)
                return;

            WorldHit hit = WorldRaycaster.Raycast(viewWorld, player.EyePosition, player.ViewDirection);
            if (!hit.Hit)
                return;

            // Clicking one of your own pieces selects it (or deselects).
            if (hit.Piece is { } clicked && haveTeam && clicked.Team == myTeam)
            {
                selectedPiece = ReferenceEquals(selectedPiece, clicked) ? null : clicked;
                return;
            }

            if (selectedPiece is null || !CanCommand())
                return;

            if (selectedPiece.Kind == PieceKind.Pawn)
            {
                if (viewWorld.HasMinerals(hit.X, hit.Z))
                {
                    netClient.SendMine(selectedPiece.Id, hit.X, hit.Z);
                    Console.WriteLine($"[order] Pawn #{selectedPiece.Id} -> mine {BoardGeometry.FloorToSquare(hit.X, hit.Z)}");
                    selectedPiece = null;
                }

                return;
            }

            if (viewValidator.CanMove(myTeam, selectedPiece, hit.X, hit.Z))
            {
                netClient.SendMove(selectedPiece.Id, hit.X, hit.Z);
                Console.WriteLine($"[move] {selectedPiece.Kind} #{selectedPiece.Id} -> {BoardGeometry.FloorToSquare(hit.X, hit.Z)}");
                selectedPiece = null;
            }
        }

        void ApplySnapshot(NetMessage msg)
        {
            viewWorld.ClearMinerals();
            if (msg.Minerals is not null)
            {
                foreach (MineralState m in msg.Minerals)
                    viewWorld.SetMinerals(m.X, m.Z, m.Count);
            }

            var incoming = new HashSet<int>();
            if (msg.Pieces is not null)
            {
                foreach (PieceState ps in msg.Pieces)
                {
                    incoming.Add(ps.Id);
                    Piece? piece = null;
                    foreach (Piece p in viewWorld.Pieces)
                    {
                        if (p.Id == ps.Id)
                        {
                            piece = p;
                            break;
                        }
                    }

                    if (piece is null)
                    {
                        piece = new Piece(ps.Id, ps.Team, ps.Kind, ps.X, ps.Z);
                        viewWorld.AddExistingPiece(piece);
                    }

                    piece.X = ps.X;
                    piece.Z = ps.Z;
                    piece.HomeX = ps.HomeX;
                    piece.HomeZ = ps.HomeZ;
                    piece.State = ps.State;
                    piece.TargetX = ps.TargetX;
                    piece.TargetZ = ps.TargetZ;
                    piece.MineTimer = ps.MineTimer;
                    piece.StepDx = ps.StepDx;
                    piece.StepDz = ps.StepDz;
                    piece.StepProgress = ps.StepProgress;
                    piece.IsMoving = ps.IsMoving;
                    piece.MoveFromX = ps.MoveFromX;
                    piece.MoveFromZ = ps.MoveFromZ;
                    piece.MoveToX = ps.MoveToX;
                    piece.MoveToZ = ps.MoveToZ;
                    piece.MoveProgress = ps.MoveProgress;
                    piece.MoveDuration = ps.MoveDuration;
                    piece.MoveArcHeight = ps.MoveArcHeight;
                }
            }

            for (int i = viewWorld.Pieces.Count - 1; i >= 0; i--)
            {
                if (!incoming.Contains(viewWorld.Pieces[i].Id))
                    viewWorld.RemovePiece(viewWorld.Pieces[i]);
            }

            waiting = msg.Waiting ?? false;
            double newCountdown = msg.Countdown ?? 0;
            if (countdown > 0 && newCountdown <= 0 && msg.Winner is null && !waiting)
                goFlashTimer = 0.9f;
            countdown = newCountdown;
            winner = msg.Winner;
            snapWhiteMinerals = msg.WhiteMinerals ?? 0;
            snapBlackMinerals = msg.BlackMinerals ?? 0;
            matchSeconds = msg.MatchSeconds ?? 0;
            if (msg.Stats is not null)
                lastStats = msg.Stats;
            haveSnapshot = true;
        }

        void HandleEvent(NetMessage msg)
        {
            switch (msg.Event)
            {
                case "captured":
                    if (msg.CapturedTeam is Team ct && msg.X is int cx && msg.Z is int cz)
                    {
                        Console.WriteLine($"[capture] {ct} piece on {BoardGeometry.FloorToSquare(cx, cz)}");
                        particles.EmitCapture(cx + 0.5f, 0.55f, cz + 0.5f, ct);
                    }

                    break;

                case "bought":
                {
                    PieceKind kind = msg.Kind ?? PieceKind.Pawn;
                    bool ok = msg.Ok ?? false;
                    int slot = kind switch
                    {
                        PieceKind.Pawn => 0,
                        PieceKind.Knight => 1,
                        PieceKind.Bishop => 2,
                        PieceKind.Rook => 3,
                        PieceKind.Queen => 4,
                        _ => 0,
                    };
                    buyFlashSlot = slot;
                    buyFlashSuccess = ok;
                    buyFlashTimer = BuyFlashDuration;
                    Console.WriteLine(ok ? $"[buy] {kind}" : $"[buy] {kind} failed");
                    break;
                }

                case "go":
                    goFlashTimer = 0.9f;
                    break;
            }
        }

        window.Load += () =>
        {
            ClientLog.Write($"[window] event Load START | {WinSnap()}");
            LogMonitors("load");
            renderer.Initialize(window);
            ClientLog.Write($"[window] renderer initialized | {WinSnap()}");

            input = window.CreateInput();
            keyboard = input.Keyboards.Count > 0 ? input.Keyboards[0] : null;
            mouse = input.Mice.Count > 0 ? input.Mice[0] : null;
            ClientLog.Write($"[input] devices keyboards={input.Keyboards.Count} mice={input.Mice.Count} keyboard={(keyboard is null ? "none" : "ok")} mouse={(mouse is null ? "none" : "ok")}");

            if (settings.Fullscreen)
            {
                ClientLog.Write("[fullscreen] startup: settings.Fullscreen=true -> applying initial fullscreen");
                ApplyFullscreen();
            }
            else
            {
                ClientLog.Write($"[fullscreen] startup: settings.Fullscreen=false, staying windowed | {WinSnap()}");
            }

            // Window event logging; each event also enables per-frame logging for a short burst.
            window.Move += pos =>
            {
                logFramesRemaining = Math.Max(logFramesRemaining, 30);
                ClientLog.Write($"[window] event Move pos={pos.X},{pos.Y} | {WinSnap()}");
            };
            window.Resize += size =>
            {
                logFramesRemaining = Math.Max(logFramesRemaining, 30);
                ClientLog.Write($"[window] event Resize size={size.X}x{size.Y} | {WinSnap()}");
            };
            window.FramebufferResize += size =>
            {
                logFramesRemaining = Math.Max(logFramesRemaining, 30);
                ClientLog.Write($"[window] event FramebufferResize fb={size.X}x{size.Y} | {WinSnap()}");
            };
            window.StateChanged += state =>
            {
                logFramesRemaining = Math.Max(logFramesRemaining, 30);
                ClientLog.Write($"[window] event StateChanged state={state} | {WinSnap()}");
            };
            window.FocusChanged += focused =>
            {
                logFramesRemaining = Math.Max(logFramesRemaining, 30);
                ClientLog.Write($"[window] event FocusChanged focused={focused} | {WinSnap()}");
            };

            if (keyboard is not null)
            {
                keyboard.KeyDown += (_, key, _) =>
                {
                    if (key == Key.F11)
                    {
                        // OS key auto-repeat keeps sending KeyDown every ~30 ms while F11 is held,
                        // and the KeyUp of a press that switches window mode is not reliably
                        // delivered. So decide purely from the real-time gap between KeyDown
                        // events: a gap under 0.6 s belongs to the same press (auto-repeat or a
                        // duplicate event from the window mode switch); a longer gap is a new
                        // press. (Do not use window.Time here: it stalls across a transition.)
                        long nowTicks = Stopwatch.GetTimestamp();
                        double gap = lastF11DownTicks == 0
                            ? double.MaxValue
                            : (nowTicks - lastF11DownTicks) / (double)Stopwatch.Frequency;
                        lastF11DownTicks = nowTicks;
                        ClientLog.Write($"[input] KeyDown F11 gap={gap:0.000}s ({(gap >= 0.6 ? "=> toggle" : "=> IGNORED by 0.6s gap rule")}) | {WinSnap()}");
                        if (gap >= 0.6)
                            ToggleFullscreen();
                        ClientLog.Write($"[input] KeyDown F11 handler done | {WinSnap()}");
                        return;
                    }

                    ClientLog.Write($"[input] KeyDown {key} screen={screen} | {WinSnap()}");

                    if (IsMenuScreen(screen))
                    {
                        HandleMenuKey(key);
                        return;
                    }

                    if (screen != Screen.Playing)
                        return;

                    if (key == Key.Escape)
                    {
                        if (winner is not null)
                            LeaveMatch(Screen.Main, null);
                        else
                            SetMouseCaptured(!mouseCaptured);
                        return;
                    }

                    if (winner is not null && (key == Key.Enter || key == Key.KeypadEnter))
                    {
                        LeaveMatch(Screen.Main, null);
                        return;
                    }

                    int? slot = key switch
                    {
                        Key.Number1 => 0,
                        Key.Number2 => 1,
                        Key.Number3 => 2,
                        Key.Number4 => 3,
                        Key.Number5 => 4,
                        _ => null,
                    };

                    if (slot is not null)
                        selectedSlot = slot.Value;
                };

                keyboard.KeyUp += (_, key, _) =>
                {
                    ClientLog.Write($"[input] KeyUp {key} screen={screen} | {WinSnap()}");
                };
            }

            if (mouse is not null)
            {
                mouse.MouseMove += (_, position) =>
                {
                    if (screen != Screen.Playing || !mouseCaptured || shotPath is not null)
                        return;

                    if (hasLastMouse)
                    {
                        float dx = position.X - lastMouse.X;
                        float dy = position.Y - lastMouse.Y;
                        if (dx != 0f || dy != 0f)
                            player.AddLook(dx, dy);
                    }

                    lastMouse = position;
                    hasLastMouse = true;
                };

                mouse.MouseDown += (_, button) =>
                {
                    if (IsMenuScreen(screen))
                    {
                        if (button != MouseButton.Left)
                            return;

                        Vector2 p = ToFramebuffer(mouse);
                        var fb = window.FramebufferSize;
                        switch (screen)
                        {
                            case Screen.Main:
                            {
                                var l = MenuLayout.MainMenu(fb.X, fb.Y);
                                if (l.Multiplayer.Contains(p.X, p.Y))
                                {
                                    mainSelected = 0;
                                    OpenMultiplayer();
                                }
                                else if (l.SinglePlayer.Contains(p.X, p.Y))
                                {
                                    mainSelected = 1;
                                    OpenSinglePlayer();
                                }
                                else if (l.Settings.Contains(p.X, p.Y))
                                {
                                    mainSelected = 2;
                                    OpenSettings();
                                }

                                break;
                            }
                            case Screen.Multiplayer:
                            {
                                var l = MenuLayout.Multiplayer(fb.X, fb.Y);
                                if (l.Back.Contains(p.X, p.Y))
                                {
                                    GoMain();
                                }
                                else if (l.IpField.Contains(p.X, p.Y))
                                {
                                    focusedField = 0;
                                    status = "";
                                }
                                else if (l.PortField.Contains(p.X, p.Y))
                                {
                                    focusedField = 1;
                                    status = "";
                                }
                                else if (l.HostButton.Contains(p.X, p.Y))
                                {
                                    StartHosting(dev: false);
                                }
                                else if (l.JoinButton.Contains(p.X, p.Y))
                                {
                                    StartJoining();
                                }

                                break;
                            }
                            case Screen.SinglePlayer:
                            {
                                var l = MenuLayout.SinglePlayer(fb.X, fb.Y);
                                if (l.Back.Contains(p.X, p.Y))
                                {
                                    GoMain();
                                }
                                else if (l.Start.Contains(p.X, p.Y))
                                {
                                    StartCpuMatch();
                                }
                                else
                                {
                                    for (int i = 0; i < 3; i++)
                                    {
                                        if (l.Levels[i].Contains(p.X, p.Y))
                                        {
                                            SetCpuDifficulty((BotDifficulty)i);
                                            break;
                                        }
                                    }
                                }

                                break;
                            }
                            case Screen.Settings:
                            {
                                var l = MenuLayout.Settings(fb.X, fb.Y);
                                if (l.Back.Contains(p.X, p.Y) || l.BackToMenu.Contains(p.X, p.Y))
                                {
                                    GoMain();
                                    break;
                                }

                                for (int i = 0; i < l.Rows.Length; i++)
                                {
                                    if (l.Rows[i].Contains(p.X, p.Y))
                                    {
                                        settingsRow = i;
                                        ChangeSetting(i, 1);
                                        break;
                                    }
                                }

                                break;
                            }
                        }

                        return;
                    }

                    if (screen != Screen.Playing || netClient is null)
                        return;

                    // Post-match stats screen: click the Back to Menu button.
                    if (winner is not null)
                    {
                        if (button == MouseButton.Left)
                        {
                            Vector2 p = ToFramebuffer(mouse);
                            var fb = window.FramebufferSize;
                            if (MenuLayout.StatsBackButton(fb.X, fb.Y).Contains(p.X, p.Y))
                                LeaveMatch(Screen.Main, null);
                        }

                        return;
                    }

                    if (!mouseCaptured)
                    {
                        SetMouseCaptured(true);
                        return;
                    }

                    if (button == MouseButton.Left)
                    {
                        HandleClick();
                    }
                    else if (button == MouseButton.Right && CanCommand())
                    {
                        netClient.SendBuy(HotbarKinds[selectedSlot]);
                    }
                };

                mouse.Scroll += (_, wheel) =>
                {
                    if (screen != Screen.Playing || !mouseCaptured || wheel.Y == 0f)
                        return;

                    int direction = wheel.Y > 0f ? -1 : 1;
                    selectedSlot = (selectedSlot + direction + HotbarSlots) % HotbarSlots;
                };
            }

            // Startup mode: menu, dev preview host, explicit host, or direct connect.
            if (devPreview)
            {
                StartHosting(dev: true);
            }
            else if (connectArg is not null)
            {
                string target = connectArg;
                int port = 25000;
                int colon = target.LastIndexOf(':');
                if (colon > 0 && int.TryParse(target[(colon + 1)..], out int parsedPort))
                {
                    port = parsedPort;
                    target = target[..colon];
                }

                hostInput = target;
                portInput = port.ToString();
                BeginConnect(target, port);
            }
            else if (hostRequested)
            {
                StartHosting(dev: false);
            }
            else if (cpuRequested)
            {
                StartHosting(dev: false, vsCpu: true);
            }
            else
            {
                SetMouseCaptured(false);
            }
        };

        window.Render += delta =>
        {
            long frameStart = Stopwatch.GetTimestamp();
            frameNumber++;
            double realGapMs = renderLastFrameTicks == 0
                ? 0
                : (frameStart - renderLastFrameTicks) * 1000.0 / Stopwatch.Frequency;
            double silkDeltaMs = delta * 1000.0;
            renderLastFrameTicks = frameStart;

            if (heartbeatStartTicks == 0)
            {
                heartbeatStartTicks = frameStart;
                heartbeatFrames = 0;
                heartbeatMaxGapMs = 0;
            }

            heartbeatFrames++;
            if (realGapMs > heartbeatMaxGapMs)
                heartbeatMaxGapMs = realGapMs;
            double heartbeatElapsedMs = (frameStart - heartbeatStartTicks) * 1000.0 / Stopwatch.Frequency;
            if (heartbeatElapsedMs >= 1000.0)
            {
                ClientLog.Write($"[heartbeat] frames={heartbeatFrames} elapsedMs={heartbeatElapsedMs:0} avgMs={heartbeatElapsedMs / Math.Max(1, heartbeatFrames):0.0} maxGapMs={heartbeatMaxGapMs:0.0} | {WinSnap()}");
                heartbeatStartTicks = frameStart;
                heartbeatFrames = 0;
                heartbeatMaxGapMs = 0;
            }

            bool logFrame = logFramesRemaining > 0;
            if (logFrame)
                logFramesRemaining--;
            if (logFrame || realGapMs > 250.0)
                ClientLog.Write($"[frame] #{frameNumber} realGapMs={realGapMs:0.0} silkDeltaMs={silkDeltaMs:0.0}{(logFrame ? "" : " STALL")} | {WinSnap()}");
            long phaseLog = Stopwatch.GetTimestamp();

            double dt = Math.Min(delta, 0.1);
            float fdt = (float)dt;
            var fb = window.FramebufferSize;
            long phaseFb = Stopwatch.GetTimestamp();
            if (fb.X <= 0 || fb.Y <= 0)
                return;

            if (pendingRendererReinit)
            {
                pendingRendererReinit = false;
                ClientLog.Write($"[renderer] window mode changed -> reinitializing OpenGL at {fb.X}x{fb.Y} | {WinSnap()}");
                try
                {
                    renderer.Reinitialize(window);
                }
                catch (Exception ex)
                {
                    ClientLog.Write($"[renderer] Reinitialize FAILED: {ex.GetType().Name}: {ex.Message}");
                }

                logFramesRemaining = Math.Max(logFramesRemaining, 120);
            }

            // ----- Menu screens -----
            if (IsMenuScreen(screen))
            {
                particles.Update(fdt);
                long phaseParticles = Stopwatch.GetTimestamp();
                Vector2 mp = mouse is not null ? ToFramebuffer(mouse) : default;
                long phaseMouse = Stopwatch.GetTimestamp();
                renderer.LogThisFrame = logFrame;
                switch (screen)
                {
                    case Screen.Main:
                    {
                        var l = MenuLayout.MainMenu(fb.X, fb.Y);
                        int hover = l.Multiplayer.Contains(mp.X, mp.Y) ? 0
                            : l.SinglePlayer.Contains(mp.X, mp.Y) ? 1
                            : l.Settings.Contains(mp.X, mp.Y) ? 2
                            : -1;
                        hoverButton = hover;
                        renderer.RenderMainMenu(window, hover, mainSelected, status, statusIsError);
                        break;
                    }
                    case Screen.Multiplayer:
                    {
                        var l = MenuLayout.Multiplayer(fb.X, fb.Y);
                        int hover = l.Back.Contains(mp.X, mp.Y) ? 0
                            : l.HostButton.Contains(mp.X, mp.Y) ? 1
                            : l.JoinButton.Contains(mp.X, mp.Y) ? 2
                            : -1;
                        hoverButton = hover;
                        renderer.RenderMultiplayerMenu(window, hostInput.ToUpperInvariant(), portInput.ToUpperInvariant(),
                            focusedField, hover, status, statusIsError);
                        break;
                    }
                    case Screen.SinglePlayer:
                    {
                        var l = MenuLayout.SinglePlayer(fb.X, fb.Y);
                        int hover = l.Back.Contains(mp.X, mp.Y) ? 0 : l.Start.Contains(mp.X, mp.Y) ? 1 : -1;
                        int hl = -1;
                        for (int i = 0; i < 3; i++)
                        {
                            if (l.Levels[i].Contains(mp.X, mp.Y))
                                hl = i;
                        }

                        hoverButton = hover;
                        renderer.RenderSinglePlayerMenu(window, (int)cpuDifficulty, hl, hover, status, statusIsError);
                        break;
                    }
                    case Screen.Settings:
                    {
                        var l = MenuLayout.Settings(fb.X, fb.Y);
                        int hover = l.Back.Contains(mp.X, mp.Y) ? 0 : l.BackToMenu.Contains(mp.X, mp.Y) ? 1 : -1;
                        int hr = -1;
                        for (int i = 0; i < l.Rows.Length; i++)
                        {
                            if (l.Rows[i].Contains(mp.X, mp.Y))
                                hr = i;
                        }

                        hoverButton = hover;
                        hoverRow = hr;
                        renderer.RenderSettingsMenu(window, settings.Fullscreen, settings.VSync,
                            settings.WindowWidth, settings.WindowHeight, settings.MouseSensitivity, settings.FovDegrees,
                            settingsRow, hr, hover, status, statusIsError);
                        break;
                    }
                }

                if (menuShot && shotPath is not null)
                {
                    menuFrames++;
                    if (menuFrames >= 6)
                    {
                        renderer.CaptureFrame(window, shotPath);
                        window.Close();
                    }
                }

                if (logFrame || realGapMs > 250.0)
                {
                    long phaseDone = Stopwatch.GetTimestamp();
                    double handlerMs = (phaseDone - frameStart) * 1000.0 / Stopwatch.Frequency;
                    double Phase(long a, long b) => (b - a) * 1000.0 / Stopwatch.Frequency;
                    ClientLog.Write($"[frame] #{frameNumber} renderHandlerDoneMs={handlerMs:0.0} phases: log={Phase(frameStart, phaseLog):0.0} fbRead={Phase(phaseLog, phaseFb):0.0} particles={Phase(phaseFb, phaseParticles):0.0} mouse={Phase(phaseParticles, phaseMouse):0.0} menuPrep+renderCall={Phase(phaseMouse, phaseDone):0.0} | {WinSnap()}");
                }

                return;
            }

            // ----- Connecting -----
            if (screen == Screen.Connecting)
            {
                particles.Update(fdt);
                renderer.LogThisFrame = logFrame;
                renderer.RenderMultiplayerMenu(window, hostInput.ToUpperInvariant(), portInput.ToUpperInvariant(),
                    focusedField, -1, status, statusIsError);

                if (connectTask is not null && connectTask.IsCompleted)
                {
                    NetworkClient? c = connectTask.Result;
                    connectTask = null;
                    if (c is null)
                    {
                        bool wasCpu = connectWasCpu;
                        StopConnections();
                        screen = wasCpu ? Screen.SinglePlayer : Screen.Multiplayer;
                        status = "ERROR: CONNECTION FAILED - " + (connectError.Length > 0 ? connectError.ToUpperInvariant() : "UNKNOWN");
                        statusIsError = true;
                        hoverButton = -1;
                        SetMouseCaptured(false);
                    }
                    else
                    {
                        netClient = c;
                        screen = Screen.Playing;
                        selectedSlot = 0;
                        selectedPiece = null;
                        buyFlashTimer = 0f;
                        SetMouseCaptured(true);

                        if (cpuStartPort > 0)
                        {
                            int port = cpuStartPort;
                            cpuStartPort = -1;
                            StartCpuClient(port);
                        }
                    }
                }

                return;
            }

            // ----- Playing -----
            if (netClient is null)
                return;

            while (netClient.TryReceive(out NetMessage msg))
            {
                if (msg.Type == "welcome")
                {
                    if (msg.Full == true)
                    {
                        LeaveMatch(Screen.Multiplayer, "ERROR: SERVER IS FULL");
                        return;
                    }

                    if (msg.Team is Team t)
                    {
                        myTeam = t;
                        haveTeam = true;
                        if (cam is null)
                        {
                            if (t == Team.White)
                                player.SetPose(7f, 13.2f, 0f, -0.26f);
                            else
                                player.SetPose(7f, 0.8f, MathF.PI, -0.26f);
                        }
                    }
                }
                else if (msg.Type == "snapshot")
                {
                    ApplySnapshot(msg);
                }
                else if (msg.Type == "event")
                {
                    HandleEvent(msg);
                }
            }

            if (netClient.Disconnected)
            {
                LeaveMatch(Screen.Multiplayer, "DISCONNECTED FROM SERVER");
                return;
            }

            // Dev preview of the post-match stats screen (--stats).
            if (statsDemo && haveSnapshot && haveTeam && winner is null)
            {
                winner = myTeam;
                matchSeconds = 83;
                lastStats = MakeDemoStats();
            }

            // Post-match stats screen (releases the mouse so the button is clickable).
            if (winner is not null)
            {
                if (mouseCaptured)
                    SetMouseCaptured(false);

                Vector2 mousePos = mouse is not null ? ToFramebuffer(mouse) : default;
                backHovered = MenuLayout.StatsBackButton(fb.X, fb.Y).Contains(mousePos.X, mousePos.Y);
                renderer.RenderStats(window, myTeam, winner.Value, matchSeconds, lastStats, backHovered);

                if (shotPath is not null)
                {
                    stableFrames++;
                    if (stableFrames >= 8)
                    {
                        renderer.CaptureFrame(window, shotPath);
                        window.Close();
                    }
                }

                return;
            }

            if (goFlashTimer > 0f)
                goFlashTimer = MathF.Max(0f, goFlashTimer - fdt);
            if (buyFlashTimer > 0f)
                buyFlashTimer = MathF.Max(0f, buyFlashTimer - fdt);

            if (selectedPiece is not null && !viewWorld.Pieces.Contains(selectedPiece))
                selectedPiece = null;

            if (keyboard is not null && mouseCaptured)
                player.Update(dt, viewWorld, keyboard);

            particles.Update(fdt);
            if (haveSnapshot)
                particles.TrackWorld(viewWorld, fdt);

            Vector3 eye = player.EyePosition;
            Vector3 viewDirection = player.ViewDirection;
            hover = WorldRaycaster.Raycast(viewWorld, eye, viewDirection);

            bool active = CanCommand();
            bool hoverValidTarget = false;
            if (selectedPiece is not null && hover.Hit && !ReferenceEquals(hover.Piece, selectedPiece))
            {
                hoverValidTarget = selectedPiece.Kind == PieceKind.Pawn
                    ? viewWorld.HasMinerals(hover.X, hover.Z)
                    : viewValidator.CanMove(myTeam, selectedPiece, hover.X, hover.Z);
            }

            int minerals = haveTeam && myTeam == Team.Black ? snapBlackMinerals : snapWhiteMinerals;
            string teamName = haveTeam ? myTeam.ToString().ToUpperInvariant() : "CONNECTING";
            string title = $"Chessington  |  {teamName}  |  Minerals: {minerals}";
            if (window.Title != title)
                window.Title = title;

            // Banner: syncing / waiting / countdown / GO / win-lose.
            string? banner = null;
            var bannerColor = new Vector4(1f, 0.90f, 0.45f, 1f);
            if (!haveSnapshot)
            {
                banner = "SYNCING...";
            }
            else if (waiting)
            {
                banner = "WAITING FOR OPPONENT...";
            }
            else if (countdown > 0)
            {
                banner = $"STARTING IN {Math.Ceiling(countdown):0}";
            }
            else if (goFlashTimer > 0f)
            {
                banner = "GO!";
                bannerColor = new Vector4(0.5f, 1f, 0.55f, 1f);
            }

            // Dev preview: buy one of each piece once the (dev) match is live.
            if (demoPieces && active && !demoBought)
            {
                demoBought = true;
                foreach (PieceKind kind in new[] { PieceKind.Knight, PieceKind.Bishop, PieceKind.Rook, PieceKind.Queen, PieceKind.Pawn })
                    netClient.SendBuy(kind);
            }

            if (fxDemo && haveSnapshot && !fxSpawned)
            {
                fxSpawned = true;
                particles.EmitCapture(7f, 0.7f, 9.5f, Team.Black);
                particles.EmitCapture(5.5f, 0.6f, 6.5f, Team.White);
                for (int i = 0; i < 4; i++)
                    particles.Update(0.03f);
            }

            renderer.LogThisFrame = logFrame;
            renderer.Render(
                window,
                viewWorld,
                eye,
                viewDirection,
                selectedPiece,
                hover,
                hoverValidTarget,
                minerals,
                selectedSlot,
                mouseCaptured,
                buyFlashTimer > 0f ? buyFlashSlot : -1,
                buyFlashSuccess,
                Math.Clamp(buyFlashTimer / BuyFlashDuration, 0f, 1f),
                particles.Particles,
                banner,
                bannerColor,
                haveTeam ? $"YOU: {teamName}" : null,
                player.FovY);

            // Dev screenshot: capture once the networked state has settled.
            if (shotPath is not null)
            {
                if (haveSnapshot && haveTeam && (!demoPieces || demoBought) && (!fxDemo || fxSpawned))
                {
                    stableFrames++;
                    int need = demoPieces ? 26 : (fxDemo ? 6 : 10);
                    if (stableFrames >= need)
                    {
                        renderer.CaptureFrame(window, shotPath);
                        window.Close();
                    }
                }
            }
        };

        window.Closing += () =>
        {
            ClientLog.Write($"[window] event Closing | {WinSnap()}");
            StopConnections();
            input?.Dispose();
            renderer.Dispose();
        };

        window.Run();
        return 0;
    }
}
