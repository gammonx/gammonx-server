using GammonX.Engine.History;

using GammonX.Models.Enums;

namespace GammonX.Models.Contracts;

/// <summary>
/// Playable match state for a committed revision.
/// </summary>
public sealed class SessionState : MatchStatePayload
{
    /// <summary>Gets or sets the bot difficulty.</summary>
    public BotLevel BotLevel { get; set; }

    /// <summary>Gets or sets the last executed command.</summary>
    public string LastCommand { get; set; } = string.Empty;

    /// <summary>Gets or sets the UTC start.</summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>Gets or sets the UTC end.</summary>
    public DateTime? EndedAt { get; set; }

    /// <summary>Gets or sets the first seat flags.</summary>
    public SeatState First { get; set; } = null!;

    /// <summary>Gets or sets the second seat flags.</summary>
    public SeatState Second { get; set; } = null!;

    /// <summary>Gets or sets the player awaiting a cube response.</summary>
    public Guid? CubeOffer { get; set; }

    /// <summary>Gets or sets the started rounds in play order.</summary>
    public GameSessionState[] Games { get; set; } = [];
}

/// <summary>
/// Playable game state viewed by its active player.
/// </summary>
public sealed class GameSessionState : GameStatePayload
{
    /// <summary>Gets or sets whether the active player occupies the black seat.</summary>
    public bool Inverted { get; set; }

    /// <summary>Gets or sets the opposing player.</summary>
    public Guid OtherPlayer { get; set; }

    /// <summary>Gets or sets the UTC start.</summary>
    public DateTime? StartedAt { get; set; }

    /// <summary>Gets or sets the UTC end.</summary>
    public DateTime? EndedAt { get; set; }

    /// <summary>Gets or sets the winning player.</summary>
    public Guid? Winner { get; set; }

    /// <summary>Gets or sets the winner outcome.</summary>
    public GameResult WinnerResult { get; set; }

    /// <summary>Gets or sets the loser outcome.</summary>
    public GameResult LoserResult { get; set; }

    /// <summary>Gets or sets the awarded points.</summary>
    public int Points { get; set; }

    /// <summary>Gets or sets the current turn steps in play order.</summary>
    public UndoStep[] Undo { get; set; } = [];

    /// <summary>Gets or sets the chronological board history.</summary>
    public BoardEvent[] Events { get; set; } = [];

    /// <summary>Gets or sets the address of the first persisted history chunk.</summary>
    public string? HistoryHead { get; set; }
}

/// <summary>
/// Seat metadata supplementing the public player payload.
/// </summary>
/// <param name="IsBot">Whether the seat is automated.</param>
/// <param name="NextGameAccepted">Whether the next round was accepted.</param>
/// <param name="LastSeenUtc">Last observed activity.</param>
public sealed record SeatState(bool IsBot, bool NextGameAccepted, DateTime LastSeenUtc);

/// <summary>
/// A reversible checker move in canonical board coordinates.
/// </summary>
/// <param name="From">Source point.</param>
/// <param name="To">Destination point.</param>
/// <param name="DieIndex">Index of the consumed die.</param>
public sealed record UndoStep(int From, int To, int DieIndex);

/// <summary>
/// A history event in canonical board coordinates.
/// </summary>
/// <param name="Type">Event kind.</param>
/// <param name="IsWhite">Color of the event participant.</param>
/// <param name="Values">Rolls, move pairs, hit point or cube action.</param>
public sealed record BoardEvent(HistoryEventType Type, bool IsWhite, int[] Values);
