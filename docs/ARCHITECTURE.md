# Chessington — Architecture & Development Notes

## Solution layout

| Project | Type | Responsibility |
| --- | --- | --- |
| `Chessington.Core` | classlib | Shared state & geometry: `BoardGeometry` (floor 14×14, board 8×8 offset 3), `World` (mineral grid + pieces), `Piece` (position, work state, step/slide animation fields), `Rules` (costs, timings, heights). |
| `Chessington.Server` | classlib | `GameServer` — authoritative simulation: pawn BFS mining loop, `CanMove`, `TryMovePiece`, `TryOrderMine`, `TryBuy`, captures, win condition, per-team stats. `Net/` contains the TCP server, client, protocol and DTOs. |
| `Chessington.Server.Host` | console exe | Headless dedicated server: `Chessington.Server.Host.exe [port]`. |
| `Chessington.Client` | exe (Silk.NET + OpenGL) | Window, input, first-person player controller, renderer, HUD/menu/stats screens, particles, HUD piece icon atlas, networked client logic. |

Target framework: **.NET 10** (`net10.0`), C# with nullable + unsafe enabled in the client (OpenGL pointers).

## Simulation (server authoritative)

- `GameServer.Tick(dt)` advances the whole world. The server uses a fixed step of **1/60 s**.
- Pawns: state machine `Idle → ToMine → Mining → ToHome → (ToMine | Idle)`. Each step or mining action consumes time; positions are stored as logical tile `(X, Z)` plus sub-tile animation fields (`StepDx/StepDz/StepProgress`, or `IsMoving/MoveFrom/To/Progress` for tall pieces). `RenderX/RenderZ/RenderYOffset` derive smooth visual positions.
- Pawn navigation: BFS (`TryStepToward`) over the 14×14 floor, 8-way, blocked by minerals, any piece or reserved tile, and other pawns' home squares. Goals are: any tile adjacent to the target patch (mining) or the pawn's home square (delivery).
- Tall pieces: `TryMovePiece` validates with `CanMove` and starts a timed slide/hop (`MoveDuration` = max(0.07, distance/14) or knight hop 0.18 s). On arrival `CompleteMove` resolves captures (enemies whose `PieceOccupies` matches the destination), increments stats and checks the win condition.
- Occupancy invariant: `PieceOccupies(piece, x, z)` returns true for the current tile, a pawn's in-progress step target and a slider's reserved destination. Every occupancy check uses it, so there is never more than one piece per square.
- Win: `UpdateWinner()` sets `Winner` when one team has zero pieces left.
- Stats: per team `Minerals`, `MineralsMined`, `PiecesBought`, `PiecesLost`, `PiecesAlive`.
- Events: `GameServer.PieceCaptured(team, x, z)`.

## Multiplayer

### Topology

- **Host-and-play:** the client starts an embedded `NetworkServer` on the chosen port and connects a `NetworkClient` to `127.0.0.1` — same code path as a remote join.
- **Dedicated:** `Chessington.Server.Host` runs only `NetworkServer`.
- Server slots: first connected client = **White**, second = **Black**; further connections receive a `full` welcome and are closed. A freed slot can be taken by a new connection (match drops back to waiting and re-runs the countdown).

### Protocol

One JSON object per line over TCP (`NewLine = "\n"`), serialized with a source-generated `System.Text.Json` context (`ProtocolJsonContext`) in `src/Chessington.Server/Net/Protocol.cs`. One flat `NetMessage` class carries all message shapes (null fields omitted).

Client → server:

| `Type` | Fields | Meaning |
| --- | --- | --- |
| `move` | `PieceId`, `X`, `Z` | Start a slide/hop for one of your tall pieces |
| `mine` | `PieceId`, `X`, `Z` | Order one of your pawns to mine patch `(X,Z)` |
| `buy` | `Kind` | Buy a piece type (server replies with an event) |

Server → client:

| `Type` | Fields | Meaning |
| --- | --- | --- |
| `welcome` | `Team`, `Full` | Assigned team or rejection |
| `snapshot` | `Waiting`, `Countdown`, `Winner`, `WhiteMinerals`, `BlackMinerals`, `Pieces[]`, `Minerals[]`, `Stats[]`, `MatchSeconds` | Complete game state, sent every tick (60 Hz) |
| `event` | `Event = "captured"` (`CapturedTeam`, `X`, `Z`) | A piece was captured (drives particles + log) |
| `event` | `Event = "bought"` (`Ok`, `Kind`) | Result of your buy request (sent only to the buyer) |
| `event` | `Event = "go"` | Countdown finished |

### Server loop (`NetworkServer.GameLoopAsync`)

- Accept loop queues new `TcpClient`s; the game loop is single-threaded for the simulation (all state mutations happen there).
- Each connection has a reader task that enqueues lines into a `ConcurrentQueue` and a writer task drained from a `Channel<string>`.
- Loop: drain accepted clients → remove disconnected → accumulate real time into 1/60 s steps:
  - `UpdateMatchPhase(dt)` — waiting if fewer than 2 players, otherwise 3 s countdown (simulation and commands frozen) then `GO!`.
  - When running and no winner: drain commands, `GameServer.Tick(1/60)`, advance `MatchSeconds`.
  - Broadcast a snapshot (serialized once) and flush queued events.
- `RequireBothPlayers = false` is used by the client's dev-preview mode: starts immediately with 1 player and no countdown (and the client's dev preview starts with 100 minerals).

### Client (`NetworkClient` + `Program`)

- Reads lines in a background task into a `ConcurrentQueue<NetMessage>`; the render loop drains it.
- State machine: `Menu → Connecting → Playing` (plus post-match stats overlay).
- **Mirror world:** `viewWorld` (`World`) + `viewValidator` (`GameServer` constructed on it) are updated from every snapshot: minerals are zeroed and repopulated, pieces are upserted by `Id` (keeping object identity for selection) and removed if missing. All rendering, raycasting, hover validation (`viewValidator.CanMove`), particles (`TrackWorld`) and mining animation run against the mirror.
- Input flow: selection is local; commands are sent over `NetworkClient` (`SendMove`, `SendMine`, `SendBuy`). Selection is restricted to your own team. Buy flash is driven by the `bought` event; capture particles by the `captured` event.
- Menus: separate screens for **Main** (`RenderMainMenu`: voxel CHESSINGTON logo in the top HUD + MULTIPLAYER / SINGLE PLAYER / SETTINGS buttons centred over the arena), **Multiplayer** (`RenderMultiplayerMenu`: IP/PORT fields + HOST / JOIN), **Single Player** (`RenderSinglePlayerMenu`: a tier selector with `<` / `>` buttons around a beveled name plate for the seven levels — CLUB PLAYER … SUPER GRANDMASTER — plus a description line and an EASIER → STRONGER tier meter + START; `MenuLayout.SinglePlayer` exposes Back/Prev/LevelPlate/Next/Start rects) and **Settings** (`RenderSettingsMenu`: fullscreen, VSync, window size, mouse sensitivity, FOV). All menu pages render the live 3D arena behind them (`RenderMenuBackdrop` in `Program`, camera orbiting the board) with their UI centred. `MenuLayout` in `Ui.cs` holds the shared geometry. `Esc` goes back one screen, `F11` toggles fullscreen anywhere; settings persist in `settings.json` (`GameSettings.cs`).
- Waiting/countdown: big centre banner (`WAITING FOR OPPONENT...`, `STARTING IN n`, `GO!`); commands only sent while `CanCommand()` (team + snapshot + not waiting + countdown ≤ 0 + no winner).
- After win: `RenderStats` overlay (result, match time, table), mouse cursor released, `BACK TO MENU` button / `Enter` / `Esc` returns to the menu and disposes the connection/server.
- Black player spawns at `(7, 0.8)` with yaw `π` (looking toward the board from Black's side); White at `(7, 13.2)` yaw `0`.

## Rendering (`VoxelRenderer`)

All geometry is procedural, built on the CPU each frame into a single interleaved vertex stream (`pos3 normal3 uv2`, 32 bytes/vertex) and drawn with OpenGL 3.3:

- **World mesh** — floor tiles (grass/checkered board), mineral blocks (height = 0.25 × minerals), and every piece built by dedicated generators:
  - `AddLathe` — revolves a `(radius, height)` profile (32 sides): rook (crenellated tower with `AddArcBlock` merlons), bishop (mitre + ball finial, plus `AddMitreSlash` ribbon), pawn, queen body, crown spikes (`AddCrownSpike`) and balls (`AddBall`), knight/queen/pawn feet.
  - `AddExtrudedProfile` — ear-clipped polygon extrusion used for flat plates (knight mane crest, etc.).
  - Knight bust — `AddKnight`: Catmull-Rom smoothed spine of `(x, y, R, RZ)` nodes lofted with superellipse cross-sections, nose cap fan, mane plate, `AddSpike` ears, eye cubes.
  - Hover/selection boxes and destination square — `AddBoundingBox` (12 edge bars) and `AddTileHighlightBox`, drawn with the white `Solid` texture tile and per-batch tints.
- **Shadow mapping** — directional light (`0.62, 0.66, 0.40`, late-afternoon), 2048² depth texture attached to an FBO, orthographic light projection covering the floor. A depth-only shader renders the world mesh each frame; the main fragment shader samples the shadow map with 3×3 PCF and slope bias. Highlight/emissive and HUD passes bypass shadows.
- **Materials & smooth surfaces** — lathed pieces and the lofted knight body emit smooth per-vertex normals (with crease detection on sharp rims), and the fragment shader layers hemisphere ambient (cool sky / warm ground bounce), soft shadows, drifting cloud shadows, Blinn-Phong specular (polished piece stone, glinting ore), a sky-coloured Fresnel rim light (also keeps black pieces readable), pulsing/blooming diamond pixels plus a cyan wash on ore patches, and distance fog toward the horizon. `BlackWool` is a dark slate-blue rather than pure black.
- **Grass & flowers** — the outer grass ring carries deterministic tufts of cut-out grass blades and scattered red/yellow/blue pixel flowers (new alpha-cutout atlas tiles 9–12, crossed double-sided quads, alpha-tested in both the main and shadow passes). The world vertex shader sways foliage tiles in the wind using `uTime`/`uWind` (wind is disabled for highlights/HUD/overlays).
- **Sky** — a full-screen pass behind the world renders a vertical gradient (zenith → horizon → ground haze), a glowing sun disc/halo, and blocky drifting voxel clouds projected onto a high plane; looking down reveals a soft cloud sea below the arena. Both the sky clouds and the drifting cloud shadows on the world sample a single precomputed tileable 128×128 fbm noise texture (`CreateCloudMapTexture`) instead of running per-pixel fbm math.
- **Post-processing** — the scene renders into an HDR RGBA16F framebuffer (MSAA is off by default; `CHESSINGTON_MSAA=n` can force n samples, resolved via `BlitFramebuffer`) and is composited: half-res bright-pass + two separable gaussian blur iterations for bloom, a quarter-res sky/sun mask followed by a quarter-res radial march toward the sun's screen position for god rays, then a full-res compose into an LDR buffer (scene + bloom + rays, soft highlight rolloff, a light saturation/warmth grade and a vignette). A final FXAA pass smooths edges onto the back buffer — much cheaper than MSAA on integrated GPUs and keeps a steady 60 fps at 1080p. HUD and menu overlays are drawn afterwards, unprocessed.
- **Particles** — `ParticleSystem` (client-side, up to 2600 particles): shaped procedural sprites drawn in two batches (alpha-blended smoke/debris, then additive sparks/streaks/shockwave rings/motes). Event-driven effects in `TrackWorld`: ambient dust motes, pawn step puffs, mining chips/rock debris, mineral extraction bursts (sparks + debris + dust + ring), slide launch/trail/stop dust, knight hop trail and landing impact (dust ring, sparks, bouncing pebbles), purchase bursts and deposit gem sparkles. `EmitCapture` scales shockwave rings, streaks, sparks, a light column, voxel debris and smoke with the captured piece's value; `Program` adds hit-scaled camera shake and triggers countdown rings / GO! bursts.
- **HUD** — pixel font `PixelFont` (3×5 glyphs rendered into a 64×24 atlas), charged gem sprites get layered cyan halo passes and a hopping twinkle sparkle, procedural `HudPieceIcons` (5 × 128px smooth white outlined chess piece icons generated at startup by supersampled polygon rasterization + chamfer distance-transform outline, linear-filtered texture), and HUD batches that can switch between font and icon textures. Layout: controls hint + `YOU: WHITE/BLACK` top, centre banner, bottom 5-slot beveled hotbar (one slot per piece), white selector frame drawn last, gem row (10 gems = 10 minerals each), `MINERALS n` text, reserve bar (fill = minerals/100), hotkey/cost labels, purchase flash.
- **Menu / Stats screens** — full-screen HUD-pipeline overlays (`RenderMainMenu`, `RenderMultiplayerMenu`, `RenderSinglePlayerMenu`, `RenderSettingsMenu`, `RenderStats`), layout shared with mouse hit-testing via `MenuLayout` in `Ui.cs`. Menu pages first render `menuWorld` (the standard arena) with `Render(..., drawHud: false)` using a camera orbiting the board, then draw the HUD overlay without clearing the colour buffer (`EndOverlay(..., clearColor: false)`). Menu pages use a translucent centre panel so the rotating arena stays visible. The main-menu logo is built in real 3D by `Logo3D`: the simple 5×7 ASCII letters of CHESSINGTON become two stacked layers of Minecraft-style voxel cubes, rendered once from an overhead perspective camera (depth-tested, directional face lighting) into a transparent-background FBO texture, mipmapped, and blitted onto the HUD as the logo texture. The HUD pass can bind the font, piece-icon and logo textures per batch (`HudBatch.UseIcons` / `UseLogo`).
- **Dev screenshot capture** — `--shot file.bmp` reads back the back buffer (`glReadPixels`) and writes a 24-bit BMP.

## Dev / test flags

| Flag | Effect |
| --- | --- |
| `--shot <file.bmp>` | Render, then capture a frame and exit (dev preview auto-hosts a private solo server) |
| `--demo` | Dev preview: starts with 100 minerals and buys one of each piece |
| `--fx` | Preview capture particle bursts |
| `--menu` | Force the main menu (with `--shot` captures the menu) |
| `--screen main\|multiplayer\|singleplayer\|settings` | With `--menu`, start on that menu screen (for previews/screenshots) |
| `--stats` | Preview the post-match stats screen (with `--shot`) |
| `--cam x z yaw pitch` | Fixed camera pose for previews (disables mouse look while `--shot` is used) |
| `--profile` | Logs per-frame render phase timings (`[render] WorldFrame ...`) to `window-debug.log` for FPS work |
| `--host` / `--port n` | Skip the menu, host a real game |
| `--connect host:port` | Skip the menu, join a game |

## Building & publishing

```powershell
dotnet build
dotnet run --project src/Chessington.Client
dotnet run --project src/Chessington.Server.Host -- 25000

# self-contained Windows releases
dotnet publish src/Chessington.Client -c Release -r win-x64 --self-contained true -o artifacts/client
dotnet publish src/Chessington.Server.Host -c Release -r win-x64 --self-contained true -o artifacts/server
```

## Known limitations

- Exactly two players per match, one board, no lobby/spectators, no automatic rematch (return to the menu to host/join again).
- No NAT traversal / relay: the host must be reachable on the network (port forward / LAN / firewall rule).
- Snapshots are sent at 60 Hz and applied as-is; there is no client-side prediction or interpolation (fine on LAN/loopback, adds slight stepping on high-latency links).
- No sound, no in-game chat.
- Dev-preview modes (`--demo`, `--fx`, etc.) host a private non-match server for quick visual inspection.
