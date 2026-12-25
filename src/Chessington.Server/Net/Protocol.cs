using System.Text.Json;
using System.Text.Json.Serialization;
using Chessington.Core;

namespace Chessington.Server.Net;

/// <summary>Single flat message shape used both directions (only relevant fields are serialized).</summary>
public sealed class NetMessage
{
    public string Type { get; set; } = "";

    // welcome
    public Team? Team { get; set; }
    public bool? Full { get; set; }

    // snapshot
    public bool? Waiting { get; set; }
    public double? Countdown { get; set; }
    public Team? Winner { get; set; }
    public int? WhiteMinerals { get; set; }
    public int? BlackMinerals { get; set; }
    public List<PieceState>? Pieces { get; set; }
    public List<MineralState>? Minerals { get; set; }
    public double? MatchSeconds { get; set; }
    public List<TeamStats>? Stats { get; set; }

    // events
    public string? Event { get; set; }
    public bool? Ok { get; set; }
    public PieceKind? Kind { get; set; }
    public Team? CapturedTeam { get; set; }
    public int? X { get; set; }
    public int? Z { get; set; }

    // commands
    public int? PieceId { get; set; }
}

public sealed class PieceState
{
    public int Id { get; set; }
    public Team Team { get; set; }
    public PieceKind Kind { get; set; }
    public int X { get; set; }
    public int Z { get; set; }
    public int HomeX { get; set; }
    public int HomeZ { get; set; }
    public PawnState State { get; set; }
    public int TargetX { get; set; }
    public int TargetZ { get; set; }
    public double MineTimer { get; set; }
    public int StepDx { get; set; }
    public int StepDz { get; set; }
    public double StepProgress { get; set; }
    public bool IsMoving { get; set; }
    public int MoveFromX { get; set; }
    public int MoveFromZ { get; set; }
    public int MoveToX { get; set; }
    public int MoveToZ { get; set; }
    public float MoveProgress { get; set; }
    public float MoveDuration { get; set; }
    public float MoveArcHeight { get; set; }
}

public sealed class MineralState
{
    public int X { get; set; }
    public int Z { get; set; }
    public int Count { get; set; }
}

public sealed class TeamStats
{
    public Team Team { get; set; }
    public int Minerals { get; set; }
    public int Mined { get; set; }
    public int Bought { get; set; }
    public int Lost { get; set; }
    public int Remaining { get; set; }
}

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, PropertyNameCaseInsensitive = true)]
[JsonSerializable(typeof(NetMessage))]
internal partial class ProtocolJsonContext : JsonSerializerContext
{
}

public static class Protocol
{
    public static string Serialize(NetMessage message) =>
        JsonSerializer.Serialize(message, ProtocolJsonContext.Default.NetMessage);

    public static NetMessage? Deserialize(string line)
    {
        try
        {
            return JsonSerializer.Deserialize(line, ProtocolJsonContext.Default.NetMessage);
        }
        catch
        {
            return null;
        }
    }
}
