using GammonX.Models.Contracts;
using GammonX.Models.Enums;
using GammonX.Models.Helpers;

using System.Text;

namespace GammonX.Server.Models
{
	// <inheritdoc />
	public sealed class MatchHistoryImpl : IMatchHistory
	{
		// <inheritdoc />
		public Guid Id { get; private set; }

		// <inheritdoc />
		public string Name { get; private set; }

		// <inheritdoc />
		public Guid Player1 { get; private set; }

		// <inheritdoc />
		public Guid Player2 { get; private set; }

		// <inheritdoc />
		public DateTime StartedAt { get; private set; }

		// <inheritdoc />
		public DateTime EndedAt { get; private set; }

		// <inheritdoc />
		public int Length { get; private set; }

		// <inheritdoc />
		public IGameHistory[] Games { get; private set; }

		// <inheritdoc />
		public HistoryFormat Format => HistoryFormat.MAT;

		private int WhitePoints { get; init; }

		private int BlackPoints { get; init; }

		private MatchHistoryImpl()
		{
			Name = string.Empty;
			Games = Array.Empty<IGameHistory>();
		}

		public static IMatchHistory Create(IMatchSessionModel model)
		{
			var playedGames = model.GetGameSessions()
				.OfType<IGameSessionModel>()
				.Where(gs => gs.Phase == GamePhase.GameOver)
				.ToArray();
			return new MatchHistoryImpl()
			{
				Id = model.Id,
				Name = ConstructMatchName(model),
				Player1 = model.Player1.Id,
				Player2 = model.Player2.Id,
				WhitePoints = model.Player1.Points,
				BlackPoints = model.Player2.Points,
				StartedAt = model.StartedAt ?? throw new InvalidOperationException("Cannot create history for a match that has not started."),
				EndedAt = model.EndedAt ?? throw new InvalidOperationException("Cannot create history for a match that has not ended."),
				Length = playedGames.Length,
				Games = playedGames.Select(gs => gs.GetHistory(model.Player1.Id, model.Player2.Id)).ToArray()
			};

		}

		/// <summary>
		/// Converts this match history into a string representation.
		/// </summary>
		/// <returns>Converted string representation.</returns>
		public override string ToString()
		{
			var stringBuilder = new StringBuilder();
			stringBuilder.AppendLine($";[Match '{Id}']");
			stringBuilder.AppendLine($";[Name '{Name}']");
			stringBuilder.AppendLine($";[Player 1 White Checkers '{Player1}']");
			stringBuilder.AppendLine($";[Player 2 Black Checkers '{Player2}']");
			stringBuilder.AppendLine($";[Started At '{DateTimeHelper.FormatUtc(StartedAt)}']");
			stringBuilder.AppendLine($";[Ended At '{DateTimeHelper.FormatUtc(EndedAt)}']");
			stringBuilder.AppendLine($";[Length '{Length}']");
			// A between-round resignation awards match points without changing the last game.
			AppendAward(stringBuilder, "White", Player1, WhitePoints);
			AppendAward(stringBuilder, "Black", Player2, BlackPoints);
			foreach (var game in Games)
			{
				stringBuilder.AppendLine(game.ToString());
			}
			return stringBuilder.ToString();
		}

		private void AppendAward(StringBuilder builder, string seat, Guid player, int total)
		{
			var gamePoints = Games.Where(game => game.WinnerPlayerId == player).Sum(game => game.Points);
			var award = total - gamePoints;
			if (award != 0)
			{
				builder.AppendLine($";[{seat} Match Award '{award}']");
			}
		}

		private static string ConstructMatchName(IMatchSessionModel model)
		{
			return $"{model.Variant} {model.Modus} {model.Type}";
		}
	}
}
