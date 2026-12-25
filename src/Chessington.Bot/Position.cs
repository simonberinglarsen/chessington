using Chessington.Core;
using Chessington.Server;
using Chessington.Server.Net;

namespace Chessington.Bot;

/// <summary>
/// A self-contained view of the match built from a network snapshot or a live GameServer.
/// The brain only ever reads a Position, so the exact same logic runs live, offline and in lookahead.
/// </summary>
public sealed class Position
{
    public World World { get; }
    public int WhiteMinerals { get; set; }
    public int BlackMinerals { get; set; }
    public Team? Winner { get; set; }
    public bool Waiting { get; set; }
    public double Countdown { get; set; }
    public double MatchSeconds { get; set; }

    public bool Running => !Waiting && Countdown <= 0 && Winner is null;

    private Position(World world)
    {
        World = world;
    }

    public int MineralsOf(Team team) => team == Team.White ? WhiteMinerals : BlackMinerals;

    public static Position FromSnapshot(NetMessage msg)
    {
        var world = new World();
        if (msg.Minerals is not null)
        {
            foreach (MineralState m in msg.Minerals)
                world.SetMinerals(m.X, m.Z, m.Count);
        }

        if (msg.Pieces is not null)
        {
            foreach (PieceState ps in msg.Pieces)
            {
                var p = new Piece(ps.Id, ps.Team, ps.Kind, ps.X, ps.Z);
                Copy(ps, p);
                world.AddExistingPiece(p);
            }
        }

        return new Position(world)
        {
            WhiteMinerals = msg.WhiteMinerals ?? 0,
            BlackMinerals = msg.BlackMinerals ?? 0,
            Winner = msg.Winner,
            Waiting = msg.Waiting ?? false,
            Countdown = msg.Countdown ?? 0,
            MatchSeconds = msg.MatchSeconds ?? 0,
        };
    }

    public static Position FromServer(GameServer server, double matchSeconds)
    {
        var world = new World();
        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                int c = server.World.MineralsAt(x, z);
                if (c > 0)
                    world.SetMinerals(x, z, c);
            }
        }

        foreach (Piece sp in server.World.Pieces)
        {
            var p = new Piece(sp.Id, sp.Team, sp.Kind, sp.X, sp.Z);
            Copy(sp, p);
            world.AddExistingPiece(p);
        }

        return new Position(world)
        {
            WhiteMinerals = server.GetMinerals(Team.White),
            BlackMinerals = server.GetMinerals(Team.Black),
            Winner = server.Winner,
            Waiting = false,
            Countdown = 0,
            MatchSeconds = matchSeconds,
        };
    }

    /// <summary>Builds a fresh authoritative GameServer holding exactly this state, for lookahead ticks.</summary>
    public GameServer ToSimulation()
    {
        var world = new World();
        for (int z = 0; z < BoardGeometry.FloorSize; z++)
        {
            for (int x = 0; x < BoardGeometry.FloorSize; x++)
            {
                int c = World.MineralsAt(x, z);
                if (c > 0)
                    world.SetMinerals(x, z, c);
            }
        }

        foreach (Piece sp in World.Pieces)
        {
            var p = new Piece(sp.Id, sp.Team, sp.Kind, sp.X, sp.Z);
            Copy(sp, p);
            world.AddExistingPiece(p);
        }

        var server = new GameServer(world, 0);
        server.AddMinerals(Team.White, WhiteMinerals);
        server.AddMinerals(Team.Black, BlackMinerals);
        return server;
    }

    private static void Copy(PieceState s, Piece p)
    {
        p.HomeX = s.HomeX;
        p.HomeZ = s.HomeZ;
        p.State = s.State;
        p.TargetX = s.TargetX;
        p.TargetZ = s.TargetZ;
        p.MineTimer = s.MineTimer;
        p.StepDx = s.StepDx;
        p.StepDz = s.StepDz;
        p.StepProgress = s.StepProgress;
        p.IsMoving = s.IsMoving;
        p.MoveFromX = s.MoveFromX;
        p.MoveFromZ = s.MoveFromZ;
        p.MoveToX = s.MoveToX;
        p.MoveToZ = s.MoveToZ;
        p.MoveProgress = s.MoveProgress;
        p.MoveDuration = s.MoveDuration;
        p.MoveArcHeight = s.MoveArcHeight;
    }

    private static void Copy(Piece s, Piece d)
    {
        d.HomeX = s.HomeX;
        d.HomeZ = s.HomeZ;
        d.State = s.State;
        d.TargetX = s.TargetX;
        d.TargetZ = s.TargetZ;
        d.MineTimer = s.MineTimer;
        d.StepDx = s.StepDx;
        d.StepDz = s.StepDz;
        d.StepProgress = s.StepProgress;
        d.IsMoving = s.IsMoving;
        d.MoveFromX = s.MoveFromX;
        d.MoveFromZ = s.MoveFromZ;
        d.MoveToX = s.MoveToX;
        d.MoveToZ = s.MoveToZ;
        d.MoveProgress = s.MoveProgress;
        d.MoveDuration = s.MoveDuration;
        d.MoveArcHeight = s.MoveArcHeight;
    }
}
