using GammonX.DynamoDb.Items;

using GammonX.Models.Contracts;
using GammonX.Models.History;

namespace GammonX.Lambda.Extensions
{
	public static class ContractExtensions
	{
		public static PlayerItem ToPlayer(this PlayerRecordContract contract)
		{
			var playerItem = new PlayerItem()
			{
				Id = contract.Id,
				UserName = contract.UserName,
				CreatedAt = DateTime.UtcNow
			};
			return playerItem;
		}

		public static GameItem ToGame(this GameRecordContract contract, IParsedGameHistory history)
		{
			var diceDoubles = history.DoubleDiceCount(contract.PlayerId);
			var turnCount = history.TurnCount(contract.PlayerId);
			var points = history.Points;
			var startedAt = history.StartedAt;
			var endedAt = history.EndedAt;
			var duration = history.Duration();
			var modus = history.Modus;
			var gameItem = new GameItem()
			{
				Id = contract.Id,
				PlayerId = contract.PlayerId,
				MatchId = contract.MatchId,
				Length = turnCount,
				Modus = modus,
				Points = points,
				EndedAt = endedAt,
				StartedAt = startedAt,
				Result = contract.Result,
				DiceDoubles = diceDoubles,
				DoublingCubeValue = contract.DoublingCubeValue,
				Duration = duration,
				PipesLeft = contract.PipesLeft,
			};
			return gameItem;
		}

		public static GameHistoryItem ToGameHistory(this GameRecordContract contract)
		{
			var gameHistoryItem = new GameHistoryItem()
			{
				GameId = contract.Id,
				Data = contract.GameHistory,
				Format = contract.Format
			};
			return gameHistoryItem;
		}

		public static MatchItem ToMatch(this MatchRecordContract contract, IParsedMatchHistory history)
		{
			var avgDiceDoubles = history.AvgDoubleDiceCount(contract.PlayerId);
			var avgDuration = history.AvgDuration();
			var avgPipesLeft = contract.AvgPipesLeft();
			var avgTurns = history.AvgTurnCount(contract.PlayerId);
			var gammons = contract.GammonCount();
			var backGammons = contract.BackgammonCount();
			var avgDoubles = history.AvgDoubleOfferCount(contract.PlayerId);
			var points = history.PointCount(contract.PlayerId);
			var matchItem = new MatchItem()
			{
				Id = contract.Id,
				PlayerId = contract.PlayerId,
				Length = history.Length,
				Modus = contract.Modus,
				BotLevel = contract.BotLevel,
                Points = points,
				EndedAt = history.EndedAt,
				StartedAt = history.StartedAt,
				Result = contract.Result,
				Variant = contract.Variant,
				Type = contract.Type,
				Duration = history.EndedAt - history.StartedAt,
				AvgDoubleDices = avgDiceDoubles,
				AvgDuration = avgDuration,
				AvgPipesLeft = avgPipesLeft,
				AvgTurns = avgTurns,
				Gammons = gammons,
				Backgammons = backGammons,
				AvgDoubles = avgDoubles,
			};
			return matchItem;
		}

		public static MatchHistoryItem ToMatchHistory(this MatchRecordContract contract)
		{
			var gameHistoryItem = new MatchHistoryItem()
			{
				MatchId = contract.Id,
				Data = contract.MatchHistory,
				Format = contract.Format
			};
			return gameHistoryItem;
		}

        public static PlayerRatingResponseContract ToResponse(this PlayerRatingItem item)
        {
            return new PlayerRatingResponseContract()
            {
                Rating = item.Rating
            };
        }

        public static PlayerGamesResponseContract ToGamesResponse(this IEnumerable<GameItem> items)
        {
            return new PlayerGamesResponseContract
            {
                Games = items.Select(item => new GameSummaryContract
                {
                    Id = item.Id,
                    MatchId = item.MatchId,
                    Result = item.Result,
                    Modus = item.Modus,
                    Points = item.Points,
                    Length = item.Length,
                    StartedAt = item.StartedAt,
                    EndedAt = item.EndedAt,
                    DurationMilliseconds = item.Duration.Ticks / TimeSpan.TicksPerMillisecond,
                    PipesLeft = item.PipesLeft,
                    DiceDoubles = item.DiceDoubles,
                    DoublingCubeValue = item.DoublingCubeValue,
                }).ToList()
            };
        }

        /// <summary>
        /// Converts a stored match of a player into its summary for the match listing.
        /// </summary>
        /// <param name="item">The match item of the player.</param>
        /// <returns>The match summary.</returns>
        public static MatchSummaryContract ToMatchSummary(this MatchItem item)
        {
            return new MatchSummaryContract
            {
                Id = item.Id,
                Variant = item.Variant,
                Type = item.Type,
                Modus = item.Modus,
                BotLevel = item.BotLevel,
                Result = item.Result,
                Points = item.Points,
                OpponentPoints = item.OpponentPoints,
                Length = item.Length,
                StartedAt = item.StartedAt,
                EndedAt = item.EndedAt,
            };
        }

        private static double AvgPipesLeft(this MatchRecordContract contract)
		{
			var lostGames = GetGames(contract).Where(game => game.PipesLeft > 0).ToList();
			return lostGames.Count > 0 ? lostGames.Average(game => game.PipesLeft) : 0.0;
		}

		private static int GammonCount(this MatchRecordContract contract)
		{
			return GetGames(contract).Count(g => g.Result == Models.Enums.GameResult.Gammon);
		}

		private static int BackgammonCount(this MatchRecordContract contract)
		{
			return GetGames(contract).Count(g => g.Result == Models.Enums.GameResult.Backgammon);
		}

		private static IEnumerable<GameRecordContract> GetGames(MatchRecordContract contract)
		{
			return contract.Games?.Where(game => game is not null) ?? Enumerable.Empty<GameRecordContract>();
		}
	}
}
