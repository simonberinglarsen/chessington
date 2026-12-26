# Chessington — Rules

Chessington is a real-time 1v1 game: Minecraft-style first-person world + chess-like pieces + a mining economy.

## World

- The floor is a **14×14** walkable grid of voxel tiles.
- The **8×8 board** sits in the centre (files a–h map to floor x = 3..10, ranks 1–8 map to floor z = 10..3; White's home rank 1 is nearest the camera, Black's rank 8 is far).
- The outer 3-tile ring is open grass. It is walkable by the first-person **player only** — pieces and pawns can never leave the 8×8 board.
- A band of **mineral patches** fills board ranks **4 and 5** (16 tiles).
  - Each patch starts as a full **1×1×1 block** holding **4 minerals**.
  - Each mineral mined removes **25% of the block height**: `1.0 → 0.75 → 0.5 → 0.25 → gone`.
  - When empty the tile is plain floor again.

## Starting position and economy

- Both players start with **0 minerals** and two pawns: White on **d1 / e1**, Black on **d8 / e8**.
- Currency is displayed as **minerals** (delivered by pawns).

| Piece | Cost | Moves like |
| --- | --- | --- |
| Pawn | 1 | worker (mining orders) |
| Knight | 3 | chess knight (L-shape, jumps) |
| Bishop | 4 | chess bishop (diagonal slider) |
| Rook | 5 | chess rook (orthogonal slider) |
| Queen | 9 | chess queen (rook + bishop) |

- Buying a piece deducts its cost and spawns it on the first free square of your own back rank (rank 1 for White, rank 8 for Black; order d, e, c, f, b, g, a, h). Pawn home squares and occupied squares are skipped. If no square is free or you cannot afford it, the purchase fails.

## Pawns and mining

- A pawn moves **1 square per step in any of 8 directions**, always staying on the 8×8 board. Steps take 0.5 s.
- To mine, select one of your pawns and click a mineral patch (must still contain minerals).
- Pawns **cannot stand on mineral patches or on other pieces**, and never leave the 8×8 board (edge patches are mined from the adjacent in-board squares). They pathfind (BFS, 8-way) around minerals, pieces, and other pawns' home squares to the nearest free tile **adjacent** to the target patch that lies on the board.
- Mining one mineral takes **1.0 s** of standing adjacent to the patch (with a chopping animation).
- After extracting 1 mineral the pawn carries it back to its **home square** (the square it started on / spawned on), delivers it (+1 mineral), and — if the patch still has minerals — automatically walks back to mine again, until the patch is empty.
- If a patch is emptied by someone else the pawn stops.
- A pawn that is hauling a mineral home cannot be re-ordered until it delivers.
- A pawn cannot capture: it never enters a tile occupied by another piece.

## Moving knight, bishop, rook and queen

- **Every piece stays on the 8×8 board.** The outer grass ring is not a playable square; moves whose destination is off the board are rejected (red hover box).
- Because the mineral band spans ranks 4 and 5, the board is split into two halves at the start: sliders can only cross once a whole column (or diagonal gap) is mined clear, and a knight can only cross by landing on a cleared tile. The double-pawn hole opening exists precisely to open such a crossing.
- Click your piece (it gets a yellow selection box), then click a destination square.
  - While a piece is selected the hovered destination tile is outlined **green** if legal, **red** if illegal.
- **No piece may enter or land on a mineral patch** (pawns mine from adjacent tiles; all others are blocked).
- **One piece per square** at all times:
  - Sliding pieces cannot pass through any piece (own or enemy) or mineral patch.
  - You cannot land on your own piece.
  - You can land on an **enemy** piece: it is **captured** (removed) when you arrive.
  - A square that another piece is moving into is reserved; pawn move targets and sliding destinations count as occupied.
- **Knight** — L-shape `(±1, ±2)` or `(±2, ±1)`, jumps over everything (minerals, pawns, pieces), but cannot land on minerals or own pieces.
- **Bishop** — any distance diagonally.
- **Rook** — any distance orthogonally.
- **Queen** — either of the above.
- Moves are **fast animations, not teleports**: sliders travel at **14 tiles/second** (minimum 0.07 s per order); the knight hops in **0.18 s** with a small vertical arc. Captures are resolved on arrival.
- A piece that is sliding cannot be given another order mid-move.

## First-person player (client)

- You exist in the shared world in first person: WASD, mouse look, Shift sprint.
- You cannot walk through pawns or tall pieces; low partly-mined mineral blocks (≤ 0.5 height) are stepped over smoothly.
- `Space` jumps (apex ≈ 1.23 blocks): enough to jump **onto** untouched 1-block mineral patches (1.0 high) and pawns (1.0 high). Tall pieces (1.35–1.55) cannot be jumped onto from the ground directly.
- The player does not affect simulation rules: it has no collision with game capture logic and cannot capture pieces.

## Winning

- A team with **no pieces left** loses; the other team wins.
- Simulation freezes on the winning capture and the server includes final stats.
- The stats screen shows for both teams: **minerals mined**, **minerals now**, **pieces bought**, **pieces lost**, **pieces left**, plus the match time. Click **BACK TO MENU** or press `Enter` / `Esc` to return to the main menu.

## Match flow (multiplayer)

1. Host creates a game (server binds the chosen port; host is **White**).
2. Second player joins (becomes **Black**). Extra connections are rejected as full.
3. While fewer than two players are connected the game shows `WAITING FOR OPPONENT...` and commands are ignored.
4. When both are present a **3-second countdown** runs (`STARTING IN 3 / 2 / 1`), simulation and commands are frozen. Then `GO!` flashes and the match starts.
5. If a player disconnects the match drops back to waiting; a new player taking the free team restarts the countdown.
6. After the win, players view stats and return to the menu (no automatic rematch).

## Timings & constants (summary)

| Constant | Value |
| --- | --- |
| Pawn step time | 0.5 s |
| Mining time per mineral | 1.0 s |
| Slide speed (B/R/Q) | 14 tiles/s, min 0.07 s |
| Knight hop | 0.18 s, arc height 0.28 |
| Player eye height / radius | 2.00 / 0.30 |
| Player walk / sprint | 4.3 / 5.8 units per second |
| Jump speed / gravity | 8.0 / 26 (apex ≈ 1.23) |
| Countdown | 3.0 s |
| Server tick & snapshot rate | 60 Hz |
| Mineral block height | 0.25 × remaining minerals (1.0 at 4) |
