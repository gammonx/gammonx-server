using GammonX.Models.Enums;

namespace GammonX.Server.Bot;

/// <summary>
/// Provides stable player identities for each bot difficulty across matches and rating histories.
/// </summary>
public static class WellKnownBotPlayers
{
    /// <summary>
    /// Connection ID reserved for all server-controlled bots, independent of their player identity and difficulty.
    /// </summary>
    public const string ConnectionId = "gammonx-bot";

    /// <summary>
    /// Gets the reserved player ID for the specified bot level.
    /// </summary>
    /// <param name="botLevel">Supported bot difficulty.</param>
    /// <returns>The stable player ID for this difficulty.</returns>
    /// <exception cref="ArgumentException">The level is unsupported.</exception>
    public static Guid GetBotPlayerId(BotLevel botLevel)
    {
        return botLevel.GetPlayerId();
    }
}
