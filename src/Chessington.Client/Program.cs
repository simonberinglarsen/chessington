using System.Diagnostics;
using System.Numerics;
using Chessington.Bot;
using Chessington.Client.Audio;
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
        "clubplayer" or "club" => BotDifficulty.ClubPlayer,
        "tournamentplayer" or "tournament" => BotDifficulty.TournamentPlayer,
        "nationalmaster" or "national" or "nm" => BotDifficulty.NationalMaster,
        "fidemaster" or "fide" or "fm" => BotDifficulty.FideMaster,
        "internationalmaster" or "international" or "im" or "easy" or "e" => BotDifficulty.InternationalMaster,
        "grandmaster" or "gm" or "normal" or "n" or "medium" => BotDifficulty.Grandmaster,
        "supergrandmaster" or "sgm" or "hard" or "h" => BotDifficulty.SuperGrandmaster,
        _ => BotDifficulty.Grandmaster,
    };

    private const int CpuLevelCount = 7;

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
        5 => "MusicEnabled",
        6 => "MasterVolume",
        7 => "SfxVolume",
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
        bool profileFrames = false;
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
                case "--profile":
                    profileFrames = true;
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
        var menuWorld = World.CreateStandard();
        var viewValidator = new GameServer(viewWorld, 0);
        GameAudio? audio = null;

        player.Jumped += () => audio?.PlayUi(SoundId.Jump);
        player.Landed += speed => audio?.PlayUi(
            SoundId.Land,
            pitch: 1.02f - 0.12f * Math.Clamp(speed / 12f, 0f, 1f),
            gainScale: 0.7f + 0.45f * Math.Clamp(speed / 9f, 0f, 1.2f));
        player.SteppedUp += () => audio?.PlayUi(SoundId.FootstepStone, pitch: 1.12f, gainScale: 0.55f);
        player.Footstepped += surface =>
        {
            SoundId id = surface switch
            {
                FootstepSurface.Grass => SoundId.FootstepGrass,
                FootstepSurface.Mineral => SoundId.FootstepMineral,
                _ => SoundId.FootstepStone,
            };
            audio?.PlayUi(id, pitch: 0.94f + Random.Shared.NextSingle() * 0.12f);
        };

        Screen screen = forceMenu && screenArg is not null ? ParseScreenArg(screenArg) : Screen.Main;
        IInputContext? input = null;
        IKeyboard? keyboard = null;
        IMouse? mouse = null;
        bool mouseCaptured = false;
        bool hasLastMouse = false;
        Vector2 lastMouse = default;

        // Networking / match state.
        NetworkServer? hostServer = null;
        int hostSharePort = 0;
        string? hostLanIp = null;
        Task<string?>? hostExternalIpTask = null;
        string? hostExternalIp = null;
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
        float shakeTimer = 0f;
        float shakeDuration = 0.28f;
        float shakeAmp = 0f;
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
        bool menuPointerActive = false;
        bool menuMouseInitialized = false;
        Vector2 lastMenuMouse = default;
        Screen lastRenderedScreen = screen;
        double menuClock = 0;
        int settingsRow = 0;
        int hoverRow = -1;
        int lastHoverPieceId = -1;
        bool lastHoverValidTarget = false;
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

        // Audio / world-event tracking state.
        float[] slotPitches = { 1.0f, 1.122f, 1.26f, 1.498f, 1.682f };
        double[] lastDepositAt = { -10.0, -10.0 };
        int[] depositCombo = { 0, 0 };
        var recentlyRemoved = new List<(PieceKind Kind, Team Team, int X, int Z, bool WasStepping, int StepDx, int StepDz, bool WasMoving, int MoveToX, int MoveToZ)>();
        var pendingLandings = new List<(PieceKind Kind, Team Team, int X, int Z)>();
        var recentCaptures = new List<(int X, int Z, double At)>();
        var mineralScratch = new int[BoardGeometry.FloorSize, BoardGeometry.FloorSize];

        double NowSeconds() => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

        static float PieceSelectPitch(PieceKind kind) => kind switch
        {
            PieceKind.Pawn => 1.5f,
            PieceKind.Knight => 1.26f,
            PieceKind.Bishop => 1.0f,
            PieceKind.Rook => 0.84f,
            PieceKind.Queen => 0.67f,
            _ => 1.0f,
        };

        static int SlideVariant(float moveDuration) =>
            moveDuration <= 0.11f ? 0 : moveDuration <= 0.20f ? 1 : moveDuration <= 0.33f ? 2 : 3;

        static SoundId CaptureSound(PieceKind kind) => kind switch
        {
            PieceKind.Knight => SoundId.CaptureKnight,
            PieceKind.Bishop => SoundId.CaptureBishop,
            PieceKind.Rook => SoundId.CaptureRook,
            PieceKind.Queen => SoundId.CaptureQueen,
            _ => SoundId.CapturePawn,
        };

        static SoundId BuySound(PieceKind kind) => kind switch
        {
            PieceKind.Knight => SoundId.BuyKnight,
            PieceKind.Bishop => SoundId.BuyBishop,
            PieceKind.Rook => SoundId.BuyRook,
            PieceKind.Queen => SoundId.BuyQueen,
            _ => SoundId.BuyPawn,
        };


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
            shakeTimer = 0f;
            shakeAmp = 0f;
            snapWhiteMinerals = 0;
            snapBlackMinerals = 0;
            matchSeconds = 0;
            lastStats = null;
            backHovered = false;
            demoBought = false;
            fxSpawned = false;
            stableFrames = 0;
            buyFlashTimer = 0f;
            recentlyRemoved.Clear();
            pendingLandings.Clear();
            recentCaptures.Clear();
            depositCombo[0] = depositCombo[1] = 0;
            lastDepositAt[0] = lastDepositAt[1] = -10.0;
            lastHoverPieceId = -1;
            lastHoverValidTarget = false;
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
            audio?.PlayUi(SoundId.UiSelect, pitch: slotPitches[(int)difficulty % slotPitches.Length]);
        }

        void CycleCpuDifficulty(int direction)
        {
            SetCpuDifficulty((BotDifficulty)WrapIndex((int)cpuDifficulty + direction, CpuLevelCount));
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
            audio?.PlayUi(SoundId.UiSetting, pitch: settings.Fullscreen ? 1.0f : 0.84f);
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

        void ApplyAudioSettings()
        {
            if (audio is null)
                return;
            audio.MasterVolume = (float)settings.MasterVolume;
            audio.SfxVolume = (float)settings.SfxVolume;
            audio.MusicEnabled = settings.MusicEnabled;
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
                case 5:
                    settings.MusicEnabled = !settings.MusicEnabled;
                    ApplyAudioSettings();
                    settings.Save();
                    break;
                case 6:
                {
                    int idx = GameSettings.NearestIndex(GameSettings.VolumeSteps, settings.MasterVolume);
                    idx = WrapIndex(idx + direction, GameSettings.VolumeSteps.Length);
                    ClientLog.Write($"[settings] MasterVolume {settings.MasterVolume} -> {GameSettings.VolumeSteps[idx]}");
                    settings.MasterVolume = GameSettings.VolumeSteps[idx];
                    ApplyAudioSettings();
                    settings.Save();
                    break;
                }
                case 7:
                {
                    int idx = GameSettings.NearestIndex(GameSettings.VolumeSteps, settings.SfxVolume);
                    idx = WrapIndex(idx + direction, GameSettings.VolumeSteps.Length);
                    ClientLog.Write($"[settings] SfxVolume {settings.SfxVolume} -> {GameSettings.VolumeSteps[idx]}");
                    settings.SfxVolume = GameSettings.VolumeSteps[idx];
                    ApplyAudioSettings();
                    settings.Save();
                    break;
                }
            }

            if (row != 0)
                audio?.PlayUi(SoundId.UiSetting, pitch: direction > 0 ? 1.0f : 0.84f);
            ClientLog.Write($"[settings] ChangeSetting done row={row}: fullscreen={settings.Fullscreen} vsync={settings.VSync} size={settings.WindowWidth}x{settings.WindowHeight} sens={settings.MouseSensitivity} fov={settings.FovDegrees} music={settings.MusicEnabled} master={settings.MasterVolume} sfx={settings.SfxVolume} | {WinSnap()}");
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
            if (string.IsNullOrEmpty(message))
                audio?.PlayUi(SoundId.UiBack);
        }

        void OpenMultiplayer()
        {
            screen = Screen.Multiplayer;
            status = "";
            statusIsError = false;
            focusedField = 0;
            hoverButton = -1;
            menuFrames = 0;
            // Prefetch the LAN and public IP while the player is on the multiplayer page so hosting shows it instantly.
            hostLanIp ??= HostAddresses.GetLocalIPv4();
            hostExternalIpTask ??= HostAddresses.GetExternalIPv4Async();
            audio?.PlayUi(SoundId.UiClick);
        }

        void OpenSinglePlayer()
        {
            screen = Screen.SinglePlayer;
            status = "";
            statusIsError = false;
            hoverButton = -1;
            menuFrames = 0;
            audio?.PlayUi(SoundId.UiClick);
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
            audio?.PlayUi(SoundId.UiClick);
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

            hostSharePort = 0;
            hostLanIp = null;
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
            audio?.PlayUi(string.IsNullOrEmpty(message) ? SoundId.UiBack : SoundId.NetError);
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
            audio?.PlayUi(SoundId.NetConnect);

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
                audio?.PlayUi(SoundId.NetError);
                return;
            }

            try
            {
                hostServer = new NetworkServer(port, dev ? 100 : Rules.StartingMinerals) { RequireBothPlayers = !dev };
                hostServer.Start();
                connectWasCpu = vsCpu;
                if (!dev && !vsCpu)
                {
                    hostSharePort = hostServer.Port;
                    hostLanIp = HostAddresses.GetLocalIPv4();
                    hostExternalIpTask ??= HostAddresses.GetExternalIPv4Async();
                    string internetStatus = hostExternalIp is not null
                        ? $"{hostExternalIp}:{hostSharePort}"
                        : hostExternalIpTask is null ? "unavailable" : "looking up";
                    ClientLog.Write($"[host] listening on port {hostSharePort} | LAN={(hostLanIp is null ? "unavailable" : $"{hostLanIp}:{hostSharePort}")} | internet={internetStatus}");
                }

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
                audio?.PlayUi(SoundId.NetError);
            }
        }

        void StartJoining()
        {
            string host = hostInput.Trim();
            string portText = portInput.Trim();

            // Accept both "IP" (port taken from the PORT field) and "IP:PORT" in the address field.
            int colon = host.LastIndexOf(':');
            if (colon > 0)
            {
                portText = host[(colon + 1)..].Trim();
                host = host[..colon].Trim();
            }

            if (host.Length == 0)
            {
                status = "ERROR: ENTER A SERVER ADDRESS";
                statusIsError = true;
                audio?.PlayUi(SoundId.NetError);
                return;
            }

            if (!int.TryParse(portText, out int port) || port <= 0 || port > 65535)
            {
                status = "ERROR: INVALID PORT";
                statusIsError = true;
                audio?.PlayUi(SoundId.NetError);
                return;
            }

            // Normalize the fields so the parsed address is visible while connecting.
            hostInput = host;
            portInput = port.ToString();
            StopConnections();
            connectWasCpu = false;
            BeginConnect(host, port);
        }

        (string Lan, string External) LocalShareAddresses()
        {
            hostLanIp ??= HostAddresses.GetLocalIPv4();
            if (hostExternalIpTask is null && hostExternalIp is null)
                hostExternalIpTask = HostAddresses.GetExternalIPv4Async();
            string portSuffix = int.TryParse(portInput, out int sharePort) && sharePort > 0 && sharePort <= 65535
                ? ":" + sharePort
                : "";
            string lan = hostLanIp is null ? "UNAVAILABLE" : $"{hostLanIp}{portSuffix}";
            string external = hostExternalIpTask is not null
                ? "CHECKING..."
                : hostExternalIp is null ? "UNAVAILABLE" : $"{hostExternalIp}{portSuffix}";
            return (lan, external);
        }

        void RenderMenuBackdrop(double dt)
        {
            // Live 3D arena scene behind every menu page: a looping reel of distinct flyover shots
            // (see MenuCamera) blended smoothly into one another.
            menuClock += dt;
            MenuCamera.Sample((float)menuClock, out Vector3 menuEye, out Vector3 menuTarget, out float menuFov);
            Vector3 menuDir = Vector3.Normalize(menuTarget - menuEye);
            renderer.Render(window, menuWorld, menuEye, menuDir, null, default, false, 0, 0, false, -1, false, 0f,
                particles.Particles, null, null, null, menuFov, drawHud: false);
        }

        void AppendMenuChar(char c)
        {
            bool changed = false;
            if (focusedField == 0)
            {
                if (hostInput.Length < 40)
                {
                    hostInput += c;
                    changed = true;
                }
            }
            else
            {
                if (portInput.Length < 5)
                {
                    portInput += c;
                    changed = true;
                }
            }

            if (changed)
                audio?.PlayUi(SoundId.UiType);
        }

        void HandleMenuKey(Key key)
        {
            // Keyboard navigation takes over the highlight until the pointer moves again.
            if (key is Key.Up or Key.Down or Key.W or Key.S or Key.Left or Key.Right or Key.A or Key.D or Key.Tab)
                menuPointerActive = false;

            if (screen == Screen.Main)
            {
                if (key == Key.Escape)
                {
                    audio?.PlayUi(SoundId.UiBack);
                    window.Close();
                    return;
                }

                if (key == Key.Up || key == Key.W)
                {
                    mainSelected = WrapIndex(mainSelected - 1, 4);
                    audio?.PlayUi(SoundId.UiSelect, pitch: slotPitches[mainSelected % slotPitches.Length]);
                    return;
                }

                if (key == Key.Down || key == Key.S)
                {
                    mainSelected = WrapIndex(mainSelected + 1, 4);
                    audio?.PlayUi(SoundId.UiSelect, pitch: slotPitches[mainSelected % slotPitches.Length]);
                    return;
                }

                if (key == Key.Enter || key == Key.KeypadEnter || key == Key.Space)
                {
                    if (mainSelected == 0)
                        OpenMultiplayer();
                    else if (mainSelected == 1)
                        OpenSinglePlayer();
                    else if (mainSelected == 2)
                        OpenSettings();
                    else
                    {
                        audio?.PlayUi(SoundId.UiClick);
                        window.Close();
                    }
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
                    audio?.PlayUi(SoundId.UiSelect, pitch: focusedField == 0 ? 1.0f : 1.122f);
                    return;
                }

                if (key == Key.Backspace)
                {
                    bool deleted = false;
                    if (focusedField == 0 && hostInput.Length > 0)
                    {
                        hostInput = hostInput[..^1];
                        deleted = true;
                    }
                    else if (focusedField == 1 && portInput.Length > 0)
                    {
                        portInput = portInput[..^1];
                        deleted = true;
                    }

                    if (deleted)
                        audio?.PlayUi(SoundId.UiType, pitch: 0.7f);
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
                else if (key == Key.Semicolon)
                    AppendMenuChar(':'); // Shift+; types the colon in "IP:PORT" (the key event carries no modifiers)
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

                BotDifficulty? pickedLevel = key switch
                {
                    Key.Number1 => BotDifficulty.ClubPlayer,
                    Key.Number2 => BotDifficulty.TournamentPlayer,
                    Key.Number3 => BotDifficulty.NationalMaster,
                    Key.Number4 => BotDifficulty.FideMaster,
                    Key.Number5 => BotDifficulty.InternationalMaster,
                    Key.Number6 => BotDifficulty.Grandmaster,
                    Key.Number7 => BotDifficulty.SuperGrandmaster,
                    _ => null,
                };
                if (pickedLevel is BotDifficulty picked)
                {
                    SetCpuDifficulty(picked);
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
                    audio?.PlayUi(SoundId.UiSelect, pitch: slotPitches[Math.Min(settingsRow, 4)]);
                    return;
                }

                if (key == Key.Down || key == Key.S)
                {
                    settingsRow = WrapIndex(settingsRow + 1, MenuLayout.SettingsRowCount);
                    audio?.PlayUi(SoundId.UiSelect, pitch: slotPitches[Math.Min(settingsRow, 4)]);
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
            {
                if (selectedPiece is not null)
                {
                    // Clicking away from the board is an illegal target: deselect.
                    selectedPiece = null;
                    audio?.PlayUi(SoundId.UiDeny);
                }

                return;
            }

            // Clicking one of your own pieces: with nothing selected it selects; clicking the
            // selected piece again deselects. Other own pieces are ghosted and cannot be selected
            // while a piece is active.
            if (hit.Piece is { } clicked && haveTeam && clicked.Team == myTeam)
            {
                if (selectedPiece is null)
                {
                    selectedPiece = clicked;
                    SoundId selectId = clicked.Kind == PieceKind.Knight ? SoundId.PieceSelectKnight : SoundId.PieceSelect;
                    audio?.PlayUi(selectId, pitch: PieceSelectPitch(clicked.Kind), gainScale: 1f);
                }
                else if (ReferenceEquals(selectedPiece, clicked))
                {
                    selectedPiece = null;
                    SoundId selectId = clicked.Kind == PieceKind.Knight ? SoundId.PieceSelectKnight : SoundId.PieceSelect;
                    audio?.PlayUi(selectId, pitch: PieceSelectPitch(clicked.Kind), gainScale: 0.55f);
                }
                else
                {
                    // Unselectable ghosted own piece: reject without changing the selection.
                    audio?.PlayUi(SoundId.UiDeny);
                }

                return;
            }

            if (selectedPiece is null)
                return;

            if (!CanCommand())
            {
                audio?.PlayUi(SoundId.UiDeny);
                return;
            }

            if (selectedPiece.Kind == PieceKind.Pawn)
            {
                if (viewWorld.HasMinerals(hit.X, hit.Z))
                {
                    netClient.SendMine(selectedPiece.Id, hit.X, hit.Z);
                    audio?.PlayWorld(SoundId.PawnOrder, hit.X + 0.5f, 0.8f, hit.Z + 0.5f);
                    Console.WriteLine($"[order] Pawn #{selectedPiece.Id} -> mine {BoardGeometry.FloorToSquare(hit.X, hit.Z)}");
                    // Legal order: keep the pawn selected for quick repeat orders.
                }
                else
                {
                    // Illegal target: deselect.
                    audio?.PlayUi(SoundId.UiDeny);
                    selectedPiece = null;
                }

                return;
            }

            if (viewValidator.CanMove(myTeam, selectedPiece, hit.X, hit.Z))
            {
                netClient.SendMove(selectedPiece.Id, hit.X, hit.Z);
                Console.WriteLine($"[move] {selectedPiece.Kind} #{selectedPiece.Id} -> {BoardGeometry.FloorToSquare(hit.X, hit.Z)}");
                // Legal move: keep the piece selected.
            }
            else
            {
                // Illegal destination: deselect.
                audio?.PlayUi(SoundId.UiDeny);
                selectedPiece = null;
            }
        }

        void ApplySnapshot(NetMessage msg)
        {
            bool firstSnapshot = !haveSnapshot;
            bool oldWaiting = waiting;
            double oldCountdown = countdown;
            Team? oldWinner = winner;
            int oldWhiteMinerals = snapWhiteMinerals;
            int oldBlackMinerals = snapBlackMinerals;

            // Minerals: compare old counts with the incoming snapshot to spot mining hits.
            Array.Clear(mineralScratch);
            if (msg.Minerals is not null)
            {
                foreach (MineralState m in msg.Minerals)
                {
                    if (BoardGeometry.InFloor(m.X, m.Z))
                        mineralScratch[m.X, m.Z] = m.Count;
                }
            }

            for (int z = 0; z < BoardGeometry.FloorSize; z++)
            {
                for (int x = 0; x < BoardGeometry.FloorSize; x++)
                {
                    int oldCount = viewWorld.MineralsAt(x, z);
                    int newCount = mineralScratch[x, z];
                    if (newCount >= oldCount)
                        continue;

                    for (int c = oldCount - 1; c >= newCount; c--)
                    {
                        if (c == 0)
                        {
                            audio?.PlayWorld(SoundId.MineBreak, x + 0.5f, 0.6f, z + 0.5f);
                        }
                        else
                        {
                            int stepIndex = Math.Clamp(Rules.MineralsPerPatch - 1 - c, 0, 2);
                            float jitter = 0.96f + Random.Shared.NextSingle() * 0.08f;
                            audio?.PlayWorld(SoundId.MineChip, x + 0.5f, Rules.MineralHeight(c), z + 0.5f, pitch: slotPitches[stepIndex] * jitter);
                        }
                    }
                }
            }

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
                    else
                    {
                        // Detect world transitions from the previous snapshot for sound triggers.
                        PawnState oldState = piece.State;
                        bool wasStepping = piece.IsStepping;
                        double oldStepProgress = piece.StepProgress;
                        int oldX = piece.X;
                        int oldZ = piece.Z;
                        bool wasMoving = piece.IsMoving;
                        int oldMoveToX = piece.MoveToX;
                        int oldMoveToZ = piece.MoveToZ;

                        if (ps.Kind == PieceKind.Pawn)
                        {
                            bool nowStepping = ps.StepDx != 0 || ps.StepDz != 0;
                            bool newStep = nowStepping && (!wasStepping || ps.StepProgress + 0.25f < oldStepProgress);
                            if (newStep)
                            {
                                float jitter = 0.94f + Random.Shared.NextSingle() * 0.12f;
                                audio?.PlayWorld(SoundId.PawnStep, oldX + 0.5f + ps.StepDx * 0.35f, 0.35f, oldZ + 0.5f + ps.StepDz * 0.35f, pitch: jitter);
                            }

                            if (oldState != PawnState.Mining && ps.State == PawnState.Mining)
                            {
                                audio?.PlayWorld(SoundId.PawnOrder, ps.TargetX + 0.5f, 0.6f, ps.TargetZ + 0.5f, pitch: 0.85f, gainScale: 0.7f);
                            }
                        }
                        else
                        {
                            if (!wasMoving && ps.IsMoving)
                            {
                                float sx = ps.MoveFromX + 0.5f;
                                float sz = ps.MoveFromZ + 0.5f;
                                switch (ps.Kind)
                                {
                                    case PieceKind.Knight:
                                        audio?.PlayWorld(SoundId.KnightHop, sx, 0.8f, sz);
                                        break;
                                    case PieceKind.Bishop:
                                        audio?.PlayWorld(SoundId.BishopSlide, sx, 0.8f, sz, variant: SlideVariant(ps.MoveDuration));
                                        break;
                                    case PieceKind.Rook:
                                        audio?.PlayWorld(SoundId.RookSlide, sx, 0.8f, sz, variant: SlideVariant(ps.MoveDuration));
                                        break;
                                    case PieceKind.Queen:
                                        audio?.PlayWorld(SoundId.QueenSlide, sx, 0.8f, sz, variant: SlideVariant(ps.MoveDuration));
                                        break;
                                }
                            }
                            else if (wasMoving && !ps.IsMoving)
                            {
                                pendingLandings.Add((ps.Kind, ps.Team, oldMoveToX, oldMoveToZ));
                            }
                        }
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
                Piece removed = viewWorld.Pieces[i];
                if (!incoming.Contains(removed.Id))
                {
                    recentlyRemoved.Add((removed.Kind, removed.Team, removed.X, removed.Z, removed.IsStepping, removed.StepDx, removed.StepDz, removed.IsMoving, removed.MoveToX, removed.MoveToZ));
                    viewWorld.RemovePiece(removed);
                }
            }

            // Mineral deposits: team mineral counts only ever increase by deliveries.
            if (!firstSnapshot)
            {
                PlayDepositAudio(Team.White, oldWhiteMinerals, msg.WhiteMinerals ?? 0, msg.Pieces);
                PlayDepositAudio(Team.Black, oldBlackMinerals, msg.BlackMinerals ?? 0, msg.Pieces);
            }

            // Match phase transitions.
            bool newWaiting = msg.Waiting ?? false;
            double newCountdown = msg.Countdown ?? 0;
            Team? newWinner = msg.Winner;

            if (newCountdown > 0)
            {
                int oldN = (int)Math.Ceiling(oldCountdown);
                int newN = (int)Math.Ceiling(newCountdown);
                if (newN != oldN && newN >= 1 && newN <= 3)
                {
                    audio?.PlayUi(SoundId.CountdownTick, pitch: newN == 3 ? 1.0f : newN == 2 ? 1.26f : 1.498f);
                    particles.EmitBoardPulse(7f, 0.05f, 7f, new Vector4(1.4f, 1.25f, 0.66f, 0.8f), 5.5f, 0.7f);
                }
            }

            if (oldCountdown > 0 && newCountdown <= 0 && newWinner is null && !newWaiting)
            {
                if (goFlashTimer <= 0f)
                    particles.EmitGoBurst(7f, 0.06f, 7f);
                goFlashTimer = 0.9f;
            }
            if (newWaiting && (!oldWaiting || firstSnapshot) && newWinner is null)
                audio?.PlayUi(SoundId.WaitChime);
            if (oldCountdown > 0 && newCountdown <= 0 && newWaiting && newWinner is null)
                audio?.PlayUi(SoundId.WaitChime, pitch: 0.79f, gainScale: 0.9f);
            if (newWinner is not null && oldWinner is null)
                audio?.PlayUi(newWinner == myTeam ? SoundId.Win : SoundId.Lose);

            waiting = newWaiting;
            countdown = newCountdown;
            winner = newWinner;
            snapWhiteMinerals = msg.WhiteMinerals ?? 0;
            snapBlackMinerals = msg.BlackMinerals ?? 0;
            matchSeconds = msg.MatchSeconds ?? 0;
            if (msg.Stats is not null)
                lastStats = msg.Stats;
            haveSnapshot = true;
        }

        void PlayDepositAudio(Team team, int oldCount, int newCount, List<PieceState>? pieces)
        {
            if (newCount <= oldCount)
                return;

            int teamIndex = team == Team.White ? 0 : 1;
            int deliveries = Math.Min(newCount - oldCount, 2);
            for (int k = 0; k < deliveries; k++)
            {
                double now = NowSeconds();
                if (now - lastDepositAt[teamIndex] <= 1.5)
                    depositCombo[teamIndex] = Math.Min(depositCombo[teamIndex] + 1, slotPitches.Length - 1);
                else
                    depositCombo[teamIndex] = 0;
                lastDepositAt[teamIndex] = now;

                int px = 7;
                int pz = team == Team.White ? BoardGeometry.BoardMax : BoardGeometry.BoardMin;
                if (pieces is not null)
                {
                    foreach (PieceState q in pieces)
                    {
                        if (q.Team == team && q.Kind == PieceKind.Pawn && q.X == q.HomeX && q.Z == q.HomeZ)
                        {
                            px = q.X;
                            pz = q.Z;
                            break;
                        }
                    }
                }

                audio?.PlayWorld(SoundId.Deposit, px + 0.5f, 0.7f, pz + 0.5f,
                    pitch: slotPitches[depositCombo[teamIndex]],
                    gainScale: team == myTeam ? 1f : 0.85f);
            }
        }

        void HandleEvent(NetMessage msg)
        {
            switch (msg.Event)
            {
                case "captured":
                    if (msg.CapturedTeam is Team ct && msg.X is int cx && msg.Z is int cz)
                    {
                        Console.WriteLine($"[capture] {ct} piece on {BoardGeometry.FloorToSquare(cx, cz)}");

                        // The event only carries the victim's team and tile; recover its kind from
                        // the pieces that the preceding snapshot removed.
                        PieceKind victim = PieceKind.Pawn;
                        for (int i = recentlyRemoved.Count - 1; i >= 0; i--)
                        {
                            var r = recentlyRemoved[i];
                            if (r.Team != ct)
                                continue;
                            bool occupies = (r.X == cx && r.Z == cz)
                                || (r.WasStepping && r.X + r.StepDx == cx && r.Z + r.StepDz == cz)
                                || (r.WasMoving && r.MoveToX == cx && r.MoveToZ == cz);
                            if (occupies)
                            {
                                victim = r.Kind;
                                recentlyRemoved.RemoveAt(i);
                                break;
                            }
                        }

                        particles.EmitCapture(cx + 0.5f, 0.55f, cz + 0.5f, ct, victim);

                        // Camera shake scales with the value of the captured piece.
                        shakeDuration = victim switch
                        {
                            PieceKind.Queen => 0.42f,
                            PieceKind.Rook => 0.34f,
                            PieceKind.Bishop or PieceKind.Knight => 0.30f,
                            _ => 0.25f,
                        };
                        shakeAmp = victim switch
                        {
                            PieceKind.Queen => 0.17f,
                            PieceKind.Rook => 0.11f,
                            PieceKind.Bishop or PieceKind.Knight => 0.09f,
                            _ => 0.07f,
                        };
                        shakeTimer = shakeDuration;

                        audio?.PlayWorld(CaptureSound(victim), cx + 0.5f, 0.8f, cz + 0.5f);
                        recentCaptures.Add((cx, cz, NowSeconds()));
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
                    if (ok)
                        audio?.PlayUi(BuySound(kind));
                    else
                        audio?.PlayUi(SoundId.UiDeny);
                    Console.WriteLine(ok ? $"[buy] {kind}" : $"[buy] {kind} failed");
                    break;
                }

                case "go":
                    if (goFlashTimer <= 0f)
                        particles.EmitGoBurst(7f, 0.06f, 7f);
                    goFlashTimer = 0.9f;
                    audio?.PlayUi(SoundId.Go);
                    break;
            }
        }

        void FlushPendingLandings()
        {
            if (pendingLandings.Count == 0)
                return;

            double now = NowSeconds();
            for (int i = recentCaptures.Count - 1; i >= 0; i--)
            {
                if (now - recentCaptures[i].At > 0.6)
                    recentCaptures.RemoveAt(i);
            }

            foreach (var landing in pendingLandings)
            {
                // A capture at the destination already played its (bigger) impact sound.
                bool captured = false;
                foreach (var cap in recentCaptures)
                {
                    if (cap.X == landing.X && cap.Z == landing.Z)
                    {
                        captured = true;
                        break;
                    }
                }

                if (captured)
                    continue;

                float wx = landing.X + 0.5f;
                float wz = landing.Z + 0.5f;
                switch (landing.Kind)
                {
                    case PieceKind.Knight:
                        audio?.PlayWorld(SoundId.KnightLand, wx, 0.8f, wz);
                        break;
                    case PieceKind.Bishop:
                        audio?.PlayWorld(SoundId.BishopLand, wx, 0.8f, wz);
                        break;
                    case PieceKind.Rook:
                        audio?.PlayWorld(SoundId.RookLand, wx, 0.8f, wz);
                        break;
                    case PieceKind.Queen:
                        audio?.PlayWorld(SoundId.QueenLand, wx, 0.8f, wz);
                        break;
                }
            }

            pendingLandings.Clear();
        }

        window.Load += () =>
        {
            ClientLog.Write($"[window] event Load START | {WinSnap()}");
            LogMonitors("load");
            renderer.Initialize(window);
            ClientLog.Write($"[window] renderer initialized | {WinSnap()}");
            audio = GameAudio.TryCreate();
            ApplyAudioSettings();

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
                        {
                            LeaveMatch(Screen.Main, null);
                        }
                        else if (!haveSnapshot || waiting || countdown > 0)
                        {
                            // Pre-match (hosting / waiting for an opponent / countdown): Esc cancels
                            // and returns to the main menu instead of just toggling the mouse.
                            LeaveMatch(Screen.Main, null);
                        }
                        else
                        {
                            SetMouseCaptured(!mouseCaptured);
                            audio?.PlayUi(mouseCaptured ? SoundId.UiClick : SoundId.UiBack);
                        }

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

                    if (slot is not null && selectedSlot != slot.Value)
                    {
                        selectedSlot = slot.Value;
                        audio?.PlayUi(SoundId.UiSelect, pitch: slotPitches[selectedSlot]);
                    }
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
                                else if (l.Exit.Contains(p.X, p.Y))
                                {
                                    mainSelected = 3;
                                    window.Close();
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
                                    audio?.PlayUi(SoundId.UiClick);
                                }
                                else if (l.PortField.Contains(p.X, p.Y))
                                {
                                    focusedField = 1;
                                    status = "";
                                    audio?.PlayUi(SoundId.UiClick);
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
                                else if (l.Prev.Contains(p.X, p.Y))
                                {
                                    CycleCpuDifficulty(-1);
                                }
                                else if (l.Next.Contains(p.X, p.Y))
                                {
                                    CycleCpuDifficulty(1);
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
                        audio?.PlayUi(SoundId.UiClick);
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
                    audio?.PlayUi(SoundId.UiSelect, pitch: slotPitches[selectedSlot]);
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

            if (screen != lastRenderedScreen)
            {
                lastRenderedScreen = screen;
                menuPointerActive = false;
                menuMouseInitialized = false;
            }

            // Music: menus play "ending"; the battle track ("level2") starts only once the
            // countdown finishes and the match goes live, and stops when either side wins.
            MusicTrack music = MusicTrack.Menu;
            if (screen == Screen.Playing)
                music = winner is null && haveSnapshot && !waiting && countdown <= 0
                    ? MusicTrack.Battle
                    : MusicTrack.None;
            audio?.SetMusic(music);

            // Finish the asynchronous external-IP lookup (prefetched on the multiplayer page / when hosting).
            if (hostExternalIpTask is not null && hostExternalIpTask.IsCompleted)
            {
                try
                {
                    hostExternalIp = hostExternalIpTask.IsCompletedSuccessfully ? hostExternalIpTask.Result : null;
                }
                catch
                {
                    hostExternalIp = null;
                }

                hostExternalIpTask = null;
                string resolved = hostExternalIp is null
                    ? "unavailable"
                    : hostSharePort > 0 ? $"{hostExternalIp}:{hostSharePort}" : hostExternalIp;
                ClientLog.Write($"[host] internet address resolved: {resolved}");
            }

            // ----- Menu screens -----
            if (IsMenuScreen(screen))
            {
                particles.Update(fdt);
                long phaseParticles = Stopwatch.GetTimestamp();
                Vector2 mp = mouse is not null ? ToFramebuffer(mouse) : default;
                if (!menuMouseInitialized)
                {
                    lastMenuMouse = mp;
                    menuMouseInitialized = true;
                }
                else if (mouse is not null && Vector2.DistanceSquared(mp, lastMenuMouse) > 0.25f)
                {
                    menuPointerActive = true;
                }

                lastMenuMouse = mp;
                bool pointerHover = menuPointerActive;
                long phaseMouse = Stopwatch.GetTimestamp();
                renderer.LogThisFrame = logFrame || profileFrames;
                RenderMenuBackdrop(dt);
                switch (screen)
                {
                    case Screen.Main:
                    {
                        var l = MenuLayout.MainMenu(fb.X, fb.Y);
                        int hover = pointerHover
                            ? (l.Multiplayer.Contains(mp.X, mp.Y) ? 0
                                : l.SinglePlayer.Contains(mp.X, mp.Y) ? 1
                                : l.Settings.Contains(mp.X, mp.Y) ? 2
                                : l.Exit.Contains(mp.X, mp.Y) ? 3
                                : -1)
                            : -1;
                        if (hover >= 0)
                            mainSelected = hover;
                        if (hover >= 0 && hover != hoverButton)
                            audio?.PlayUi(SoundId.UiHover);
                        hoverButton = hover;
                        renderer.RenderMainMenu(window, hover, mainSelected, status, statusIsError);
                        break;
                    }
                    case Screen.Multiplayer:
                    {
                        var l = MenuLayout.Multiplayer(fb.X, fb.Y);
                        int hover = pointerHover
                            ? (l.Back.Contains(mp.X, mp.Y) ? 0
                                : l.HostButton.Contains(mp.X, mp.Y) ? 1
                                : l.JoinButton.Contains(mp.X, mp.Y) ? 2
                                : -1)
                            : -1;
                        if (hover >= 0 && hover != hoverButton)
                            audio?.PlayUi(SoundId.UiHover);
                        hoverButton = hover;
                        (string lanAddr, string externalAddr) = LocalShareAddresses();
                        renderer.RenderMultiplayerMenu(window, hostInput.ToUpperInvariant(), portInput.ToUpperInvariant(),
                            focusedField, hover, status, statusIsError, lanAddr, externalAddr);
                        break;
                    }
                    case Screen.SinglePlayer:
                    {
                        var l = MenuLayout.SinglePlayer(fb.X, fb.Y);
                        int hover = pointerHover
                            ? (l.Back.Contains(mp.X, mp.Y) ? 0
                                : l.Start.Contains(mp.X, mp.Y) ? 1
                                : l.Prev.Contains(mp.X, mp.Y) ? 2
                                : l.Next.Contains(mp.X, mp.Y) ? 3
                                : -1)
                            : -1;
                        if (hover >= 0 && hover != hoverButton)
                            audio?.PlayUi(SoundId.UiHover);
                        hoverButton = hover;
                        renderer.RenderSinglePlayerMenu(window, (int)cpuDifficulty, hover, status, statusIsError);
                        break;
                    }
                    case Screen.Settings:
                    {
                        var l = MenuLayout.Settings(fb.X, fb.Y);
                        int hover = -1;
                        int hr = -1;
                        if (pointerHover)
                        {
                            hover = l.Back.Contains(mp.X, mp.Y) ? 0 : l.BackToMenu.Contains(mp.X, mp.Y) ? 1 : -1;
                            for (int i = 0; i < l.Rows.Length; i++)
                            {
                                if (l.Rows[i].Contains(mp.X, mp.Y))
                                    hr = i;
                            }
                        }

                        if (hover >= 0 && hover != hoverButton)
                            audio?.PlayUi(SoundId.UiHover);
                        if (hr >= 0 && hr != hoverRow)
                            audio?.PlayUi(SoundId.UiHover);
                        hoverButton = hover;
                        hoverRow = hr;
                        renderer.RenderSettingsMenu(window, settings.Fullscreen, settings.VSync,
                            settings.WindowWidth, settings.WindowHeight, settings.MouseSensitivity, settings.FovDegrees,
                            settings.MusicEnabled, settings.MasterVolume, settings.SfxVolume,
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
                renderer.LogThisFrame = logFrame || profileFrames;
                RenderMenuBackdrop(dt);
                (string lanAddr, string externalAddr) = LocalShareAddresses();
                renderer.RenderMultiplayerMenu(window, hostInput.ToUpperInvariant(), portInput.ToUpperInvariant(),
                    focusedField, -1, status, statusIsError, lanAddr, externalAddr);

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
                        audio?.PlayUi(SoundId.NetError);
                    }
                    else
                    {
                        netClient = c;
                        screen = Screen.Playing;
                        selectedSlot = 0;
                        selectedPiece = null;
                        buyFlashTimer = 0f;
                        SetMouseCaptured(true);
                        audio?.PlayUi(SoundId.PlayerJoin);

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

            audio?.SetListener(player.EyePosition, player.ViewDirection);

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
                        if (cam is not null)
                        {
                            player.SetPose(cam[0], cam[1], cam[2], cam[3]);
                        }
                        else if (t == Team.White)
                        {
                            player.SetPose(7f, 13.2f, 0f, -0.26f);
                        }
                        else
                        {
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

            FlushPendingLandings();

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
                bool newBackHover = MenuLayout.StatsBackButton(fb.X, fb.Y).Contains(mousePos.X, mousePos.Y);
                if (newBackHover && !backHovered)
                    audio?.PlayUi(SoundId.UiHover);
                backHovered = newBackHover;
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
            if (shakeTimer > 0f)
            {
                shakeTimer = MathF.Max(0f, shakeTimer - fdt);
                float k = shakeDuration > 0f ? shakeTimer / shakeDuration : 0f;
                k *= k;
                float st = (float)NowSeconds() * 57f;
                Vector3 shake = new(MathF.Sin(st * 1.31f), MathF.Sin(st * 1.07f + 1.3f), MathF.Sin(st * 1.19f + 2.1f));
                eye += shake * (shakeAmp * k);
                viewDirection = Vector3.Normalize(viewDirection + new Vector3(
                    MathF.Sin(st * 0.91f + 0.6f),
                    MathF.Sin(st * 1.53f),
                    MathF.Sin(st * 1.11f + 1.9f)) * (0.035f * k));
            }

            hover = WorldRaycaster.Raycast(viewWorld, eye, viewDirection);

            bool active = CanCommand();
            bool hoverUnselectableOwn = selectedPiece is not null && hover.Hit && hover.Piece is { } hown
                && hown.Team == selectedPiece.Team && !ReferenceEquals(hown, selectedPiece);
            bool hoverValidTarget = false;
            if (selectedPiece is not null && hover.Hit && !ReferenceEquals(hover.Piece, selectedPiece) && !hoverUnselectableOwn)
            {
                hoverValidTarget = selectedPiece.Kind == PieceKind.Pawn
                    ? viewWorld.HasMinerals(hover.X, hover.Z)
                    : viewValidator.CanMove(myTeam, selectedPiece, hover.X, hover.Z);
            }

            // Subtle hover feedback: crosshair over an own piece, or a target becoming valid.
            int hoveredOwnPieceId = -1;
            PieceKind hoveredOwnKind = PieceKind.Pawn;
            if (selectedPiece is null && hover.Hit && hover.Piece is { } hp && haveTeam && hp.Team == myTeam)
            {
                hoveredOwnPieceId = hp.Id;
                hoveredOwnKind = hp.Kind;
            }

            if (hoveredOwnPieceId >= 0 && hoveredOwnPieceId != lastHoverPieceId)
                audio?.PlayUi(SoundId.PieceSelect, pitch: PieceSelectPitch(hoveredOwnKind), gainScale: 0.24f);
            lastHoverPieceId = hoveredOwnPieceId;

            if (hoverValidTarget && !lastHoverValidTarget)
                audio?.PlayUi(SoundId.UiHover, pitch: 1.12f, gainScale: 0.85f);
            lastHoverValidTarget = hoverValidTarget;

            int minerals = haveTeam && myTeam == Team.Black ? snapBlackMinerals : snapWhiteMinerals;
            string teamName = haveTeam ? myTeam.ToString().ToUpperInvariant() : "CONNECTING";
            string title = $"Chessington  |  {teamName}  |  Minerals: {minerals}";
            if (window.Title != title)
                window.Title = title;

            // Banner: syncing / waiting / countdown / GO / win-lose.
            string? banner = null;
            string[]? bannerDetail = null;
            var bannerColor = new Vector4(1f, 0.90f, 0.45f, 1f);
            if (!haveSnapshot)
            {
                banner = "SYNCING...";
            }
            else if (waiting)
            {
                banner = "WAITING FOR OPPONENT...";
                if (hostSharePort > 0)
                {
                    string portText = hostSharePort.ToString();
                    string lan = hostLanIp is null ? "UNAVAILABLE" : $"{hostLanIp}:{portText}";
                    string internet = hostExternalIpTask is not null
                        ? "CHECKING..."
                        : hostExternalIp is null ? "UNAVAILABLE" : $"{hostExternalIp}:{portText}";
                    bannerDetail = new[]
                    {
                        $"LAN: {lan}",
                        $"INTERNET: {internet}",
                        "FRIENDS: MULTIPLAYER - ENTER ADDRESS - JOIN",
                    };
                }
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
                particles.EmitCapture(7f, 0.7f, 9.5f, Team.Black, PieceKind.Queen);
                particles.EmitCapture(5.5f, 0.6f, 6.5f, Team.White, PieceKind.Knight);
                particles.EmitDeposit(4.5f, 0.3f, 10.5f, Team.White);
                particles.EmitMoveShowcase();
                particles.EmitBoardPulse(7f, 0.05f, 7f, new Vector4(1.3f, 1.2f, 0.6f, 0.55f), 6f, 0.8f);
                for (int i = 0; i < 4; i++)
                    particles.Update(0.03f);
            }

            renderer.LogThisFrame = logFrame || profileFrames;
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
                player.FovY,
                bannerDetail: bannerDetail);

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
            audio?.Dispose();
            audio = null;
            input?.Dispose();
            renderer.Dispose();
        };

        window.Run();
        return 0;
    }
}

