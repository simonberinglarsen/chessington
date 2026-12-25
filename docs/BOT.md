# Chessington Bot — CPU opponent & arena

`Chessington.Bot` is a headless AI that plays Chessington as a normal player: it connects over the
regular TCP protocol and sends the same `buy` / `mine` / `move` commands a human client sends.
No game, server or protocol rules were changed to support it.

The same brain runs in three ways:

1. **Single player (`PLAY VS CPU`)** — the client starts its embedded server, the human connects
   first (White), then the CPU joins as Black (`127.0.0.1`).
2. **Standalone bot (`Chessington.Bot.Host`)** — joins any server (host-and-play, dedicated, LAN).
3. **Offline arena** — two brains play on a real `GameServer` headless as fast as possible.

## Project layout

| Path | Purpose |
| --- | --- |
| `src/Chessington.Bot/BotBrain.cs` | The decision layer: proposals, reaction/intent scheduling, economy, guards, hunters |
| `src/Chessington.Bot/BoardRules.cs` | Read-only mirrors of the server's occupancy/movement rules, threat map, pawn BFS, spawn order |
| `src/Chessington.Bot/Position.cs` | State view built from a snapshot or a `GameServer`; clones back into a `GameServer` |
| `src/Chessington.Bot/Lookahead.cs` | Capture preview: simulates the capture and the opponent's fastest recapture on the real rules |
| `src/Chessington.Bot/Evaluation.cs` | Material / lives / economy / tall-piece-dominance score |
| `src/Chessington.Bot/BotOptions.cs` | Difficulty presets, openings and build-order queues |
| `src/Chessington.Bot/BotClient.cs` | The bot's "body": TCP client feeding snapshots to the brain |
| `src/Chessington.Bot/Arena.cs` | Headless self-play runner |
| `src/Chessington.Bot.Host` | Console entry point: live bot or `arena` command |

## Human-like limits

The bot thinks in milliseconds but acts like a person:

- **Intent reaction delay** — every new intent gets a `firstSeen` timestamp; it cannot be issued
  until `firstSeen + ReactionDelay`. A capture that appears, a purchase that becomes affordable,
  an idle pawn — all wait out the same reaction time.
- **Command interval** — at most one command per `CommandInterval` (mouse-click rate).
- **Escape model** — a tall enemy piece is only captured if it cannot finish a legal escape move
  inside our arrival time minus the opponent's assumed reaction time. Pawns cannot dodge.
- **Short state-catch-up lock** — after a command the same buy/piece is ignored briefly so network
  latency cannot cause double orders.

| Difficulty | Reaction | Interval | Opening choice | Lookahead / guard | Adaptation |
| --- | --- | --- | --- | --- | --- |
| Club Player | 1.60 s | 1.40 s | Queen greed | no | no |
| Tournament Player | 1.15 s | 0.95 s | Queen greed | no | no |
| National Master (NM) | 0.90 s | 0.72 s | Queen greed | no | no |
| FIDE Master (FM) | 0.78 s | 0.58 s | Queen greed | no | no |
| International Master (IM) — old Easy | 0.65 s | 0.45 s | Queen greed | no | no |
| Grandmaster (GM) — old Normal | 0.32 s | 0.16 s | Queen / Rook / Hole | yes | yes |
| Super Grandmaster (SGM) — old Hard | 0.20 s | 0.11 s | any of the four | yes | yes |

## Openings (the strategies, encoded)

A pawn costs 1 and returns its first mineral exactly one delivery tick (≈3 s) later, so extra pawns
bought on delivery ticks are self-financing and do not delay the first big piece. The build queues
exploit that:

| Opening | Queue | First big piece |
| --- | --- | --- |
| `QUEEN` | Pawn, Pawn, Pawn, Queen, ... | Queen at ~12 s |
| `ROOK` | Pawn, Pawn, Rook, Rook, ... | Rook at ~9 s, second at ~12 s |
| `KNIGHT` | Knight, Knight, Pawn, ... | Knight at ~6 s |
| `HOLE` | Knight, Knight, Pawn, ... + both pawns mine d4/d5 | Knight at ~6 s on the hole |

`HOLE` is the double-pawn outpost strategy: both pawns target the same patch (`d4` for White, `d5`
for Black) until it is empty, opening a shielded landing tile; the first knight walks to that
outpost, holds it while it is safe, and captures anything (usually a miner) that steps onto a
covered tile. If an enemy tall piece crosses into our half, the guard switches to hunting it.

### Board confinement and lanes

Pieces and pawns never leave the 8×8 board (the outer grass ring is player-only, enforced in
`GameServer.CanMove`, `TryOrderMine` and the pawn BFS, and mirrored by `BoardRules.InPlay`).
Consequences the bot plays around:

- **The mineral band splits the board.** A slider can only cross where both patches of a column
  are empty (or a diagonal gap exists); a knight needs a cleared tile to land on. The `HOLE`
  opening creates a knight crossing at ~6 s; `QUEEN`/`ROOK` wait for a lane.
- **Pawn assignment digs lanes:** a patch whose partner patch (`same file, other band rank`) is
  already empty gets a +5 bonus, and a partially cleared partner adds a smaller bonus. Both
  sides are nudged to finish the same files, so lanes open instead of every pawn working a
  different patch.
- **Knights hunt what is reachable.** If every square from which a tall enemy could be captured
  is itself covered (a knight fortress), the hunter falls back to farming pawns rather than
  standing still.

## Other behaviour

- **Pawn assignment** — idle pawns pick the best patch by travel BFS steps, minerals remaining,
  crowding and whether the adjacent mining tiles are covered by an enemy tall piece.
- **Captures: pieces first, then pawns** — tall targets are valued above pawns; a winning capture
  is worth far more. Every candidate capture is scored by `Lookahead.PreviewCapture`, which plays
  the move and the opponent's fastest recapture on a cloned `GameServer` and evaluates the result,
  so defended pieces are not traded away.
- **Coverage map** — `BoardRules.ComputeReach` gives the earliest time each enemy tall piece can
  land on every tile (knight 0.18 s per hop, sliders distance / 14 with a 0.07 s minimum, movers
  included with remaining flight time). Hunters only path across tiles that are not covered
  (`SafeDijkstra`) and pick the route that reaches a capturable tile soonest.
- **Adaptation** — if the opponent owns more tall pieces than us, the queue is interrupted to buy
  a defensive knight as soon as 3 minerals are available (this is what lets greedy builds survive
  a knight rush).

## Arena findings

The arena runs the same brain code as the live CPU, with the reaction/interval values passed on
the command line. One round-robin with one game per pairing, reaction 0.25 s, command interval
0.12 s (16 games, ~20 s real time), with pieces confined to the 8×8 board:

| Opening | W | L | D |
| --- | --- | --- | --- |
| Queen greed | 2 | 2 | 4 |
| Rook rush | 1 | 0 | 7 |
| Knight rush | 0 | 1 | 7 |
| Hole + knight | 0 | 0 | 8 |

Before the board-confinement rule the raiders could go around the mineral band and results were
decisive (`KNIGHT` beat greedy `QUEEN` in ~11.5 s, rook rush beat queen greed in ~15.7 s). With
pieces kept on the board, crossing depends on mined lanes, and cautious symmetric play often
deadlocks (the arena reports those as draws at the 180 s cap). Decisive games still happen:
`ROOK` beat `QUEEN` as White, `QUEEN` beat `KNIGHT` as White, and the queen mirror went to Black.
The arena also asserts after every tick that no piece or pawn ever leaves the 8×8 board.

Results are deterministic per seed and shift with reaction times; re-run the arena to compare.

## Commands

```powershell
# Live bot, joins 127.0.0.1:25000
dotnet run --project src/Chessington.Bot.Host -- --opening queen --difficulty gm

# All options
dotnet run --project src/Chessington.Bot.Host -- --help

# Arena: full round robin (all openings, both colours), 3 games per pairing
dotnet run --project src/Chessington.Bot.Host -c Release -- arena --games 3

# Arena: one pairing
dotnet run --project src/Chessington.Bot.Host -c Release -- arena --white hole --black queen --games 5

# Arena: no reaction cap (pure strategy comparison)
dotnet run --project src/Chessington.Bot.Host -c Release -- arena --reaction 0 --interval 0.05 --opp-reaction 0
```

Client single-player from source: `dotnet run --project src/Chessington.Client -- --cpu`
(levels: `--cpu-level club|tournament|nm|fm|im|gm|sgm`, legacy `easy|normal|hard` aliases map to IM/GM/SGM;
in the menu: **SINGLE PLAYER** → pick a tier → **START**. The four tiers below IM are gentler versions of the
old Easy: same no-lookahead play, progressively slower reaction delays and command intervals. **GM** is the
default and matches the old Normal preset).
