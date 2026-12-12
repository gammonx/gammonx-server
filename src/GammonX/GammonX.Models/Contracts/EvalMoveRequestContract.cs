using GammonX.Models.Enums;

using System.Runtime.Serialization;
using System.Text.Json.Serialization;

namespace GammonX.Models.Contracts
{
    [DataContract]
    public class EvalMoveRequestContract
    {
        [DataMember(Name = "modus", IsRequired = true)]
        public GameModus Modus { get; set; }

        [DataMember(Name = "isWhite", IsRequired = true)]
        public bool IsWhite { get; set; }

        [DataMember(Name = "rolls", IsRequired = true )]
        public int[] Rolls { get; set; } = Array.Empty<int>();

        [DataMember(Name = "board", IsRequired = true)]
        public BoardModelContract Board { get; set; } = new BoardModelContract();

        [DataMember(Name = "botLevel", IsRequired = true)]
        public BotLevel BotLevel { get; set; } = BotLevel.Unknown;

        [DataMember(Name = "turnNumber", IsRequired = true)]
        public int? TurnNumber { get; set; }

        /// <summary>
        /// Gets or sets the points the moving player still needs to win the match, or <c>null</c> for money play.
        /// </summary>
        /// <remarks>
        /// Set together with <see cref="PointsAwayOpp"/>; the moves are then ranked by match winning chance.
        /// </remarks>
        [DataMember(Name = "pointsAwayPlayer", IsRequired = false, EmitDefaultValue = false)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? PointsAwayPlayer { get; set; }

        /// <summary>
        /// Gets or sets the points the opponent still needs to win the match, or <c>null</c> for money play.
        /// </summary>
        /// <remarks>
        /// Set together with <see cref="PointsAwayPlayer"/>; the moves are then ranked by match winning chance.
        /// </remarks>
        [DataMember(Name = "pointsAwayOpp", IsRequired = false, EmitDefaultValue = false)]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? PointsAwayOpp { get; set; }
    }
}
