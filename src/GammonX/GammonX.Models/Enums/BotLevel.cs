namespace GammonX.Models.Enums
{
    /// <summary>
    /// Describes the difficulty playing level of a bot service.
    /// </summary>
    public enum BotLevel
    {
        /// <summary>
        /// Represents the easiest bot level.
        /// </summary>
        Easy = 0,
        /// <summary>
        /// Represents the intermediate bot level.
        /// </summary>
        Medium = 1,
        /// <summary>
        /// Represents the hard bot level.
        /// </summary>
        Hard = 2,
        /// <summary>
        /// Represents the bot level which makes use of 2ply deep search.
        /// </summary>
        Expert = 3,
        /// <summary>
        /// Unknown bot level, used for error handling and default values. Should not be used in actual bot services.
        /// </summary>
        Unknown = 99,
    }

    /// <summary>
    /// Provides extension methods for the BotLevel enum.
    /// </summary>
    public static class BotLevelExtensions
    {
        /// <summary>Gets the stable participant used in lobbies and historical ratings.</summary>
        /// <param name="level">Bot difficulty.</param>
        /// <returns>The reserved player identifier.</returns>
        public static Guid GetPlayerId(this BotLevel level)
        {
            return level switch
            {
                BotLevel.Easy => new Guid("3ab8c995-d304-4680-a106-fbc4c56d4e99"),
                BotLevel.Medium => new Guid("94c286c5-ee56-4991-8da0-83e2cb21c440"),
                BotLevel.Hard => new Guid("5320200d-2c28-4d02-a2eb-e4e739ae0ac6"),
                BotLevel.Expert => new Guid("43557e28-09c4-4625-8c29-9001f0b61ea6"),
                _ => throw new ArgumentException("Unknown bot level provided.", nameof(level))
            };
        }

        /// <summary>
        /// Converts the bot level to its corresponding search depth.
        /// </summary>
        /// <param name="botLevel">The bot level to convert.</param>
        /// <returns>The corresponding search depth for the given bot level.</returns>
        public static SearchDepth ToSearchDepth(this BotLevel botLevel)
        {
            return botLevel switch
            {
                BotLevel.Easy => SearchDepth.OnePly,
                BotLevel.Medium => SearchDepth.OnePly,
                BotLevel.Hard => SearchDepth.OnePly,
                BotLevel.Expert => SearchDepth.TwoPly,
                _ => SearchDepth.Unknown,
            };
        }
    }
}