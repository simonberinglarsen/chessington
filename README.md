# Chessington

Real-time multiplayer **3D chess meets Minecraft** arena game, built with **C# / .NET 10** and **Silk.NET + OpenGL 3.3**.

You spawn in first person on a 14×14 voxel floor with an 8×8 chessboard in the middle and a band of diamond-bearing mineral patches across the board. You start with two pawns and **0 minerals** — order pawns to mine, haul the minerals home, spend them on knights, bishops, rooks and queens, then move them like chess pieces (with fast slides and hops) to capture every enemy piece.

![Gameplay](docs/images/gameplay.png)

## Features

- **First-person player** — WASD + mouse look, sprint, gravity and jumping (you can hop up onto 1-block-high mineral patches and pawns)
- **Voxel arena** — 14×14 walkable floor, 8×8 board centered, procedurally generated 16×16 pixel textures, wind-swayed grass tufts and scattered red/yellow/blue pixel flowers on the outer ring, and cyan-glowing mineral patches
- **Sculpted 3D pieces** — lathed pawn/rook/bishop/queen (ball finials, crenellated tower, mitre with slash), lofted swept-spine knight with mane, ears and eyes
- **Mining economy** — pawns BFS-pathfind to a tile adjacent to a mineral patch, mine, haul the mineral home, repeat; patches are 1×1×1 blocks that lose 25% height per mineral
- **Chess movement** — knights jump in L-shapes; bishops/rooks/queens slide fast (14 tiles/s) and are blocked by minerals and every piece; landing on an enemy captures it; only one piece per square; every piece and pawn is confined to the 8×8 board (the outer grass ring is for the first-person player only)
- **Click-to-command RTS controls** — thick white hover boxes, yellow selection box, green/red destination square, 5-slot hotbar with smooth shaded piece icons (scroll wheel / 1–5 to select, right-click to buy). While one of your pieces is selected, your other pieces turn 50% semi-transparent; click one to switch selection, click the selected piece again to deselect, or click a destination/mineral patch to act and deselect
- **Look & feel** — real-time shadow mapping (PCF), smooth-shaded polished pieces with specular highlights and rim light, gradient sky with drifting voxel clouds and a cloud sea below, HDR bloom, god rays, vignette and FXAA, shaped particle effects (slide dust, knight-landing rings, debris, shockwave capture bursts, purchase/deposit sparkles, ambient motes), camera shake on captures, mining squash-and-stretch animation, HUD with glowing gem row, reserve bar and stats screen
- **Online 1v1 multiplayer** — host-and-play or dedicated headless server, 3-2-1 countdown, 60 Hz authoritative simulation and snapshots, win detection (`YOU WIN!` / `YOU LOSE!`) and a post-match stats screen. The MULTIPLAYER screen shows this PC's LAN and internet `IP:PORT` (using the current port field), and the waiting banner repeats them while hosting; the dedicated server prints them too. Friends can join with either `IP` or `IP:PORT` in one field. `Esc` while hosting/waiting/during the countdown cancels back to the main menu
- **Single player vs CPU** — **SINGLE PLAYER** → pick one of seven tiers (**CLUB PLAYER / TOURNAMENT PLAYER / NATIONAL MASTER / FIDE MASTER / INTERNATIONAL MASTER / GRANDMASTER / SUPER GRANDMASTER**) → **START** begins a local match against a Computer opponent (you are White, CPU is Black). The four lowest tiers are gentler than the old Easy (slower reactions, slower command rate, no lookahead); **INTERNATIONAL MASTER** is the old Easy, **GRANDMASTER** (default) the old Normal and **SUPER GRANDMASTER** the old Hard. The CPU reacts with a human-like delay and plays real strategies: greedy pawn economy into a queen, rook rushes, knight raids, and the double-pawn hole + knight outpost trap
- **Settings & fullscreen** — **SETTINGS** (from the main menu) toggles fullscreen, VSync, window size, mouse sensitivity, field of view, music on/off, master level and SFX level; settings are saved to `settings.json` next to the client. **F11** toggles borderless fullscreen from any screen, including mid-match. Every menu page renders the live 3D arena behind it with a looping directed camera reel (overhead crane, edge tracking, close orbit, dolly push-in/back-out, weaving swoop and spiral reveal) blended smoothly between shots; the main menu shows a Minecraft-style voxel **CHESSINGTON** logo (3D block letters rendered from above into a 2D texture) above MULTIPLAYER / SINGLE PLAYER / SETTINGS button bars centred over the arena
- **Offline bot arena** — the same AI brain can self-play matches headless as fast as the CPU allows, to test and tune strategies
- **Music** — bundled CC0 chiptune loops by Juhani Junkala (all 5 tracks): `ending` plays on the main UI/menus; when the match countdown finishes (at GO) the in-game music starts and stops when either side wins — chosen randomly per match from `title screen`, `level1`, `level2` and `level3` (never the same track twice in a row); all loops are seamless

| Menu | Settings | Stats |
| --- | --- | --- |
| ![Menu](docs/images/menu.png) | ![Settings](docs/images/settings.png) | ![Stats](docs/images/stats.png) |

![Particles](docs/images/particles.png)

## Download & Play

Grab the latest release from the [Releases page](https://github.com/simonberinglarsen/chessington/releases/latest):

| Asset | Description |
| --- | --- |
| `Chessington-Client-win-x64-v0.3.0.zip` | Game client (Windows x64, self-contained) — includes host-and-play and join menu |
| `Chessington-Server-win-x64-v0.3.0.zip` | Dedicated headless server (Windows x64, self-contained) |

Unzip and run `Chessington.Client.exe` (no .NET install needed). Run `Chessington.Server.Host.exe [port]` for a dedicated server (default port `25000`).

### Two-player quick start

1. **Host:** launch `Chessington.Client.exe`, open **MULTIPLAYER**, keep `PORT` as `25000` (your **LAN** and **INTERNET** `IP:PORT` addresses are shown under the buttons), click **HOST** (or press `F1`). You are **White**. While waiting for an opponent the game shows those addresses in the waiting banner — tell one of them to your friend (same Wi-Fi/LAN: use the LAN address; over the internet: use the INTERNET address and make sure port `25000` is forwarded/allowed through your firewall on the host machine). Changed your mind? Press `Esc` to cancel hosting and return to the main menu.
2. **Join:** launch a second client, open **MULTIPLAYER**, enter the address your friend gave you (`IP` or `IP:PORT`) in **HOST ADDRESS**, click **JOIN** (or press `Enter`). You are **Black**.
3. When both players are connected a **3-2-1 countdown** starts, then **GO!** — the battle music starts, mine minerals, buy pieces, capture all enemy pieces to win.

> On another machine the host must allow the game / port `25000` through the firewall and be reachable on the network.

### Dedicated server

```powershell
# from the release zip
.\Chessington.Server.Host.exe 25000

# or from source
dotnet run --project src/Chessington.Server.Host -- 25000
```

The server console prints its **LAN** and **INTERNET** address (`IP:PORT`) at startup. Then both players start the client and click **JOIN** with that address.

### Run from source

Requirements: .NET 10 SDK, Windows (OpenGL 3.3 capable GPU).

```powershell
dotnet run --project src/Chessington.Client
```

## Controls

### Menus
| Input | Action |
| --- | --- |
| Main: click a button, or `Up`/`Down` + `Enter` | Open **MULTIPLAYER**, **SINGLE PLAYER**, **SETTINGS** or click **EXIT GAME** to quit |
| Multiplayer: click a field or `Tab`, type, `Backspace` | Edit **HOST ADDRESS** (`IP` or `IP:PORT`) / **PORT** |
| Multiplayer: `F1` or click **HOST** | Create a multiplayer game on that port (you are White) |
| Multiplayer: `Enter` or click **JOIN** | Join the game at the host address (the port field is used when no `:PORT` is entered) |
| Single player: `Left`/`Right`, click the `<` / `>` arrows or press `1`–`7` | Choose **CLUB PLAYER**, **TOURNAMENT PLAYER**, **NATIONAL MASTER (NM)**, **FIDE MASTER (FM)**, **INTERNATIONAL MASTER (IM — old Easy)**, **GRANDMASTER (GM — old Normal, default)** or **SUPER GRANDMASTER (SGM — old Hard)**; the current tier, a description and an EASIER → STRONGER meter are shown |
| Single player: `Enter` or click **START** | Start a single-player match vs the CPU (you are White, CPU is Black) |
| Settings: `Up`/`Down` to select, `Left`/`Right`/`Enter` to change | Fullscreen, VSync, Window size, Mouse sensitivity, Field of view, Music on/off, Master level (0–100%), SFX level (0–100%) |
| `F11` (any screen, also mid-match) | Toggle borderless fullscreen; the setting is saved |
| `Esc` | Back to the main menu; quit from the main menu |

### Gameplay
| Input | Action |
| --- | --- |
| `W A S D` / mouse | Move / look (first person) |
| `Shift` | Sprint |
| `Space` | Jump (clears 1-block mineral patches and pawns) |
| Left click | Select one of your pieces (yellow box; your other pieces turn 50% semi-transparent). Click another own piece to switch selection, click the selected piece again to deselect, or click a destination / mineral patch to move/order and deselect |
| Mouse wheel / `1`–`5` | Select hotbar slot (Pawn, Knight, Bishop, Rook, Queen) |
| Right click | Buy the selected piece (spawns on your back rank) |
| `Esc` | While hosting / waiting for an opponent / during the countdown: cancel and return to the main menu. During a live match: release / recapture the mouse |
| After a win: click **BACK TO MENU** or `Enter` / `Esc` | Return to the menu |

Destination feedback while moving a piece: **green** square = legal, **red** = illegal. Combat is instant capture on landing.

## Rules in brief

- 8×8 board in the middle of a 14×14 floor; mineral band on ranks 4 and 5, four minerals per patch.
- Each player starts with two pawns (d1/e1 for White, d8/e8 for Black) and 0 minerals.
- A pawn costs 1, Knight 3, Bishop 4, Rook 5, Queen 9. New pieces spawn on your own back rank.
- Pawns move one square per step (8-way) to mine a patch from an adjacent tile, carry one mineral home, deposit +1, and repeat until the patch is empty.
- Knight jumps in L-shapes over anything; bishop/rook/queen slide and are blocked by minerals and pieces (own or enemy). An enemy piece on the landing square is captured. One piece per square, always.
- **Nobody leaves the board:** all pieces and pawns are confined to the 8×8 board. The mineral band splits the board in two until mining clears a column/gap (for sliders) or a landing tile (for knights).
- A team with no pieces left loses; the winner drives the post-match stats screen.

Full details: [docs/RULES.md](docs/RULES.md).

## Project layout

```text
Chessington.slnx
src/
  Chessington.Core/        Board geometry, World, Piece, Rules (shared by server, client mirror)
  Chessington.Server/      GameServer (authoritative simulation) + Net/ (TCP server, client, protocol)
  Chessington.Server.Host/ Headless dedicated server console
  Chessington.Client/      Silk.NET window, OpenGL renderer, HUD/menu/stats, audio (5 music tracks + procedural SFX), input, particles, icons
  Chessington.Bot/         AI brain: coverage map, lookahead, economy/tactics, build orders, TCP bot client, offline arena
  Chessington.Bot.Host/    Console bot client + arena runner
docs/
  RULES.md                 Full ruleset
  ARCHITECTURE.md          Architecture, networking protocol, rendering and build notes
  BOT.md                   How the CPU opponent works, its openings, timings and the arena
  images/                  Screenshots used in docs
```

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for the technical deep dive.

## Development / dev flags

The client accepts a few developer flags (they auto-host a private solo server; `--demo` previews with 100 minerals):

```powershell
dotnet run --project src/Chessington.Client -- --demo          # buy one of each piece for a preview
dotnet run --project src/Chessington.Client -- --menu          # boot straight into the main menu
dotnet run --project src/Chessington.Client -- --menu --screen settings --shot out.bmp   # screenshot any menu screen (main|multiplayer|singleplayer|settings)
dotnet run --project src/Chessington.Client -- --stats         # preview the post-match stats screen
dotnet run --project src/Chessington.Client -- --fx            # preview capture particle bursts
dotnet run --project src/Chessington.Client -- --host          # create a real game immediately
dotnet run --project src/Chessington.Client -- --cpu [--cpu-level club|tournament|nm|fm|im|gm|sgm]   # single player vs CPU (old easy|normal|hard still accepted)
dotnet run --project src/Chessington.Client -- --connect 127.0.0.1:25000
dotnet run --project src/Chessington.Client -- --shot out.bmp [--demo|--menu|--stats|--fx] [--cam x z yaw pitch]
dotnet run --project src/Chessington.Client -- --cpu --profile       # log per-frame render phase timings for FPS checks
```

### Bot / CPU opponent

```powershell
# Join any server as a bot player (e.g. dedicated server on 25000)
dotnet run --project src/Chessington.Bot.Host -- --port 25000 --opening queen --difficulty gm

# Offline arena: all openings play each other on the real simulation, headless and fast
dotnet run --project src/Chessington.Bot.Host -c Release -- arena --games 1

# Single pairing, e.g. does the knight rush beat the greedy queen?
dotnet run --project src/Chessington.Bot.Host -c Release -- arena --white knight --black queen --games 5
```

See [docs/BOT.md](docs/BOT.md) for the brain architecture, openings and arena results.

## Build

```powershell
dotnet build
dotnet publish src/Chessington.Client -c Release -r win-x64 --self-contained true -o artifacts/client
dotnet publish src/Chessington.Server.Host -c Release -r win-x64 --self-contained true -o artifacts/server
```

## Credits

- All music (`ending.mp3`, `title.mp3`, `level1.mp3`, `level2.mp3`, `level3.mp3`) from **"5 Chiptunes (Action)"** by Juhani Junkala (SubspaceAudio), released under CC0 — https://opengameart.org/content/5-chiptunes-action

## License

MIT — see [LICENSE](LICENSE).
