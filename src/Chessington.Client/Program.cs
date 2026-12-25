using System.Numerics;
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
        Menu,
        Connecting,
        Playing,
    }

    private static int Main(string[] args)
    {
        string? shotPath = null;
        bool demoPieces = false;
        bool fxDemo = false;
        bool forceMenu = false;
        bool statsDemo = false;
        bool hostRequested = false;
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

        bool menuShot = shotPath is not null && forceMenu;
        bool devPreview = !forceMenu && connectArg is null && !hostRequested
            && (shotPath is not null || demoPieces || fxDemo || statsDemo || cam is not null);

        var options = WindowOptions.Default;
        options.Size = new Vector2D<int>(1280, 800);
        options.Title = "Chessington";
        options.VSync = true;
        options.API = new GraphicsAPI(
            ContextAPI.OpenGL,
            ContextProfile.Core,
            ContextFlags.ForwardCompatible,
            new APIVersion(3, 3));
        options.PreferredDepthBufferBits = 24;

        using IWindow window = Window.Create(options);

        var renderer = new VoxelRenderer();
        var player = new PlayerController();
        var particles = new ParticleSystem();
        var viewWorld = new World();
        var viewValidator = new GameServer(viewWorld, 0);

        Screen screen = Screen.Menu;
        IInputContext? input = null;
        IKeyboard? keyboard = null;
        IMouse? mouse = null;
        bool mouseCaptured = false;
        bool hasLastMouse = false;
        Vector2 lastMouse = default;

        // Networking / match state.
        NetworkServer? hostServer = null;
        NetworkClient? netClient = null;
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

        void StopConnections()
        {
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

        void ReturnToMenu(string? message)
        {
            StopConnections();
            ResetMatchState();
            screen = Screen.Menu;
            selectedPiece = null;
            status = message ?? "";
            statusIsError = !string.IsNullOrEmpty(message);
            focusedField = 0;
            hoverButton = -1;
            menuFrames = 0;
            SetMouseCaptured(false);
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

        void StartHosting(bool dev)
        {
            StopConnections();
            int port;
            if (dev)
            {
                port = 0;
            }
            else if (!int.TryParse(portInput, out port) || port <= 0 || port > 65535)
            {
                status = "ERROR: INVALID PORT";
                statusIsError = true;
                screen = Screen.Menu;
                SetMouseCaptured(false);
                return;
            }

            try
            {
                hostServer = new NetworkServer(port, dev ? 100 : Rules.StartingMinerals) { RequireBothPlayers = !dev };
                hostServer.Start();
                BeginConnect("127.0.0.1", hostServer.Port);
            }
            catch (Exception ex)
            {
                hostServer?.Dispose();
                hostServer = null;
                status = "ERROR: " + ex.Message.ToUpperInvariant();
                statusIsError = true;
                screen = Screen.Menu;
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
            if (key == Key.Escape)
            {
                window.Close();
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
                StartHosting(false);
                return;
            }

            int code = (int)key;
            if (code >= (int)Key.Number0 && code <= (int)Key.Number9)
            {
                AppendMenuChar((char)('0' + (code - (int)Key.Number0)));
                return;
            }

            if (focusedField == 0)
            {
                if (code >= (int)Key.A && code <= (int)Key.Z)
                    AppendMenuChar((char)('a' + (code - (int)Key.A)));
                else if (key == Key.Period)
                    AppendMenuChar('.');
                else if (key == Key.Minus)
                    AppendMenuChar('-');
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
            renderer.Initialize(window);

            input = window.CreateInput();
            keyboard = input.Keyboards.Count > 0 ? input.Keyboards[0] : null;
            mouse = input.Mice.Count > 0 ? input.Mice[0] : null;

            if (keyboard is not null)
            {
                keyboard.KeyDown += (_, key, _) =>
                {
                    if (screen == Screen.Menu)
                    {
                        HandleMenuKey(key);
                        return;
                    }

                    if (screen != Screen.Playing)
                        return;

                    if (key == Key.Escape)
                    {
                        if (winner is not null)
                            ReturnToMenu(null);
                        else
                            SetMouseCaptured(!mouseCaptured);
                        return;
                    }

                    if (winner is not null && (key == Key.Enter || key == Key.KeypadEnter))
                    {
                        ReturnToMenu(null);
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
                    if (screen == Screen.Menu)
                    {
                        if (button != MouseButton.Left)
                            return;

                        Vector2 p = ToFramebuffer(mouse);
                        var fb = window.FramebufferSize;
                        var layout = MenuLayoutInfo.Compute(fb.X, fb.Y);
                        if (layout.HostButton.Contains(p.X, p.Y))
                            StartHosting(false);
                        else if (layout.JoinButton.Contains(p.X, p.Y))
                            StartJoining();
                        else if (layout.HostField.Contains(p.X, p.Y))
                            focusedField = 0;
                        else if (layout.PortField.Contains(p.X, p.Y))
                            focusedField = 1;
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
                            if (MenuLayoutInfo.StatsBackButton(fb.X, fb.Y).Contains(p.X, p.Y))
                                ReturnToMenu(null);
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
            else
            {
                SetMouseCaptured(false);
            }
        };

        window.Render += delta =>
        {
            double dt = Math.Min(delta, 0.1);
            float fdt = (float)dt;
            var fb = window.FramebufferSize;
            if (fb.X <= 0 || fb.Y <= 0)
                return;

            // ----- Menu -----
            if (screen == Screen.Menu)
            {
                particles.Update(fdt);
                Vector2 mp = mouse is not null ? ToFramebuffer(mouse) : default;
                var layout = MenuLayoutInfo.Compute(fb.X, fb.Y);
                hoverButton = layout.HostButton.Contains(mp.X, mp.Y) ? 0 : (layout.JoinButton.Contains(mp.X, mp.Y) ? 1 : -1);
                renderer.RenderMenu(window, hostInput.ToUpperInvariant(), portInput.ToUpperInvariant(),
                    focusedField, hoverButton, status, statusIsError);

                if (menuShot && shotPath is not null)
                {
                    menuFrames++;
                    if (menuFrames >= 6)
                    {
                        renderer.CaptureFrame(window, shotPath);
                        window.Close();
                    }
                }

                return;
            }

            // ----- Connecting -----
            if (screen == Screen.Connecting)
            {
                particles.Update(fdt);
                renderer.RenderMenu(window, hostInput.ToUpperInvariant(), portInput.ToUpperInvariant(),
                    focusedField, -1, status, statusIsError);

                if (connectTask is not null && connectTask.IsCompleted)
                {
                    NetworkClient? c = connectTask.Result;
                    connectTask = null;
                    if (c is null)
                    {
                        StopConnections();
                        screen = Screen.Menu;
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
                        ReturnToMenu("ERROR: SERVER IS FULL");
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
                ReturnToMenu("DISCONNECTED FROM SERVER");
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
                backHovered = MenuLayoutInfo.StatsBackButton(fb.X, fb.Y).Contains(mousePos.X, mousePos.Y);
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
                haveTeam ? $"YOU: {teamName}" : null);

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
            StopConnections();
            input?.Dispose();
            renderer.Dispose();
        };

        window.Run();
        return 0;
    }
}
