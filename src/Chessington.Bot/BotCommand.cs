using Chessington.Core;

namespace Chessington.Bot;

public enum BotCommandType
{
    Move,
    Mine,
    Buy,
}

/// <summary>One order for the server: mirrors the three client->server protocol commands.</summary>
public readonly record struct BotCommand(BotCommandType Type, int PieceId, int X, int Z, PieceKind Kind)
{
    public static BotCommand Move(int pieceId, int x, int z) => new(BotCommandType.Move, pieceId, x, z, default);

    public static BotCommand Mine(int pieceId, int x, int z) => new(BotCommandType.Mine, pieceId, x, z, default);

    public static BotCommand Buy(PieceKind kind) => new(BotCommandType.Buy, 0, 0, 0, kind);

    public override string ToString() => Type switch
    {
        BotCommandType.Buy => $"buy {Kind}",
        BotCommandType.Mine => $"mine #{PieceId} -> ({X},{Z})",
        _ => $"move #{PieceId} -> ({X},{Z})",
    };
}
