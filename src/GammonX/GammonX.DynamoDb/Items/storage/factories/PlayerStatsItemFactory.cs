using Amazon.DynamoDBv2.Model;

using GammonX.DynamoDb.Stats;

using System.Globalization;

using GammonX.Models.Enums;
using GammonX.Models.Helpers;

using MatchType = GammonX.Models.Enums.MatchType;

namespace GammonX.DynamoDb.Items
{
	public class PlayerStatsItemFactory : IItemFactory<PlayerStatsItem>
	{
		/// <summary>
		/// Gets a primary key like 'PLAYER#{playerId}'
		/// </summary>
		public string PKFormat => StorageKeyFormats.PlayerPartition;

		/// <summary>
		/// Gets a sort key like 'STATS#{Variant}#{Type}#{Modus}'
		/// </summary>
		public string SKPrefix => StorageKeyFormats.StatsPrefix;

		// <inheritdoc />
		public string SKFormat => StorageKeyFormats.Stats;

		// <inheritdoc />
		public string GSI1PKFormat => throw new InvalidOperationException("Global search index not applicable for this item type");

		// <inheritdoc />
		public string GSI1SKFormat => throw new InvalidOperationException("Global search index not applicable for this item type");

		// <inheritdoc />
		public string GSI1SKPrefix => throw new InvalidOperationException("Global search index not applicable for this item type");

		// <inheritdoc />
		public PlayerStatsItem CreateItem(Dictionary<string, AttributeValue> item)
		{
			var playerStatsItem = new PlayerStatsItem
			{
				PlayerId = Guid.Parse(item["PlayerId"].S),
				Variant = Enum.Parse<MatchVariant>(item["Variant"].S),
				Type = Enum.Parse<MatchType>(item["Type"].S),
				Modus = Enum.Parse<MatchModus>(item["Modus"].S),
				MatchesPlayed = int.Parse(item["MatchesPlayed"].N, CultureInfo.InvariantCulture),
				MatchesWon = int.Parse(item["MatchesWon"].N, CultureInfo.InvariantCulture),
				MatchesLost = int.Parse(item["MatchesLost"].N, CultureInfo.InvariantCulture),
				WinRate = double.Parse(item["WinRate"].N, CultureInfo.InvariantCulture),
				WinStreak = int.Parse(item["WinStreak"].N, CultureInfo.InvariantCulture),
				LongestWinStreak = int.Parse(item["LongestWinStreak"].N, CultureInfo.InvariantCulture),
				TotalPlayTime = DateTimeHelper.ParseDurationTicks(item["TotalPlayTime"].N),
				LastMatch = item.TryGetValue("LastMatch", out var lastMatchAttribute) && lastMatchAttribute.NULL != true
					? DateTimeHelper.ParseUtc(lastMatchAttribute.S)
					: null,
				SourceMatchEndedAt = item.TryGetValue("SourceMatchEndedAt", out var sourceMatchEndedAtAttribute)
					? DateTimeHelper.ParseUtc(sourceMatchEndedAtAttribute.S)
					: null,
				MatchesLast7 = int.Parse(item["MatchesLast7"].N, CultureInfo.InvariantCulture),
				MatchesLast30 = int.Parse(item["MatchesLast30"].N, CultureInfo.InvariantCulture),
				AvgGammons = double.Parse(item["AvgGammons"].N, CultureInfo.InvariantCulture),
				AvgBackgammons = double.Parse(item["AvgBackgammons"].N, CultureInfo.InvariantCulture),
				AvgDuration = DateTimeHelper.ParseDurationTicks(item["AvgDuration"].N),
				WAvgPipesLeft = double.Parse(item["WAvgPipesLeft"].N, CultureInfo.InvariantCulture),
				WAvgDoubleDices = double.Parse(item["WAvgDoubleDices"].N, CultureInfo.InvariantCulture),
				WAvgTurns = double.Parse(item["WAvgTurns"].N, CultureInfo.InvariantCulture),
				WAvgDoubles = double.Parse(item["WAvgDoubles"].N, CultureInfo.InvariantCulture),
				WAvgDuration = DateTimeHelper.ParseDurationTicks(item["WAvgDuration"].N),
			};
			return playerStatsItem;
		}

		// <inheritdoc />
		public Dictionary<string, AttributeValue> CreateItem(PlayerStatsItem item)
		{
			var variantStr = item.Variant.ToString();
			var modusStr = item.Modus.ToString();
			var typeStr = item.Type.ToString();
			var itemDict = new Dictionary<string, AttributeValue>
			{
				{ KeyAttributes.PK, new AttributeValue(item.PK) },
				{ KeyAttributes.SK, new AttributeValue(item.SK) },
				{ "ItemType", new AttributeValue(item.ItemType) },
				{ "PlayerId", new AttributeValue(item.PlayerId.ToString("D")) },
				{ "Variant", new AttributeValue(variantStr) },
				{ "Modus", new AttributeValue(modusStr) },
				{ "Type", new AttributeValue(typeStr) },
				{ "MatchesPlayed", new AttributeValue() { N = item.MatchesPlayed.ToString(CultureInfo.InvariantCulture) } },
				{ "MatchesWon", new AttributeValue() { N = item.MatchesWon.ToString(CultureInfo.InvariantCulture) } },
				{ "MatchesLost", new AttributeValue() { N = item.MatchesLost.ToString(CultureInfo.InvariantCulture) } },
				{ "WinRate", new AttributeValue() { N = item.WinRate.ToString(CultureInfo.InvariantCulture) } },
				{ "WinStreak", new AttributeValue() { N = item.WinStreak.ToString(CultureInfo.InvariantCulture) } },
				{ "LongestWinStreak", new AttributeValue() { N = item.LongestWinStreak.ToString(CultureInfo.InvariantCulture) } },
				{ "TotalPlayTime", new AttributeValue() { N = DateTimeHelper.FormatDurationTicks(item.TotalPlayTime) } },
				{ "LastMatch", item.LastMatch.HasValue
					? new AttributeValue() { S = DateTimeHelper.FormatUtc(item.LastMatch.Value) }
					: new AttributeValue() { NULL = true } },
				{ "MatchesLast7", new AttributeValue() { N = item.MatchesLast7.ToString(CultureInfo.InvariantCulture) } },
				{ "MatchesLast30", new AttributeValue() { N = item.MatchesLast30.ToString(CultureInfo.InvariantCulture) } },
				{ "AvgGammons", new AttributeValue() { N = item.AvgGammons.ToString(CultureInfo.InvariantCulture) } },
				{ "AvgBackgammons", new AttributeValue() { N = item.AvgBackgammons.ToString(CultureInfo.InvariantCulture) } },
				{ "AvgDuration", new AttributeValue() { N = DateTimeHelper.FormatDurationTicks(item.AvgDuration) } },
				{ "WAvgPipesLeft", new AttributeValue() { N = item.WAvgPipesLeft.ToString(CultureInfo.InvariantCulture) } },
				{ "WAvgDoubleDices", new AttributeValue() { N = item.WAvgDoubleDices.ToString(CultureInfo.InvariantCulture) } },
				{ "WAvgTurns", new AttributeValue() { N = item.WAvgTurns.ToString(CultureInfo.InvariantCulture) } },
				{ "WAvgDoubles", new AttributeValue() { N = item.WAvgDoubles.ToString(CultureInfo.InvariantCulture) } },
				{ "WAvgDuration", new AttributeValue() { N = DateTimeHelper.FormatDurationTicks(item.WAvgDuration) } },
			};

			if (item.SourceMatchEndedAt.HasValue)
			{
				itemDict.Add("SourceMatchEndedAt", new AttributeValue { S = DateTimeHelper.FormatUtc(item.SourceMatchEndedAt.Value) });
			}

			return itemDict;
		}

		public static PlayerStatsItem CreateItem(
			Guid playerId,
			MatchVariant variant,
			MatchType type,
			MatchModus modus,
			IEnumerable<MatchItem> matchItems)
		{
			ArgumentNullException.ThrowIfNull(matchItems);

			var matches = matchItems
				.Where(match => match is not null && (match.Result == MatchResult.Won || match.Result == MatchResult.Lost))
				.OrderBy(match => match.EndedAt)
				.ToList();

			if (matches.Count == 0)
				throw new ArgumentException("The match list must contain at least one completed match for stat calculation", nameof(matchItems));

			var matchesPlayed = matches.Count;
			var matchesWon = matches.Count(m => m.Result == MatchResult.Won);
			var matchesLost = matches.Count(m => m.Result == MatchResult.Lost);
			var winRate = (double)matchesWon / matchesPlayed;
			var (currentStreak, longestStreak) = StatsAggregator.CalculateWinStreaks(matches);
            var lastMatch = matches.Last().EndedAt;
			var totalPlayTime = SumDurations(matches);
			var now = DateTime.UtcNow;
			var matchesLast7 = matches.Count(m => m.EndedAt > now.AddDays(-7));
			var matchesLast30 = matches.Count(m => m.EndedAt > now.AddDays(-30));
			var avgGammons = matches.Average(m => Math.Max(m.Gammons, 0));
			var avgBackgammons = matches.Average(m => Math.Max(m.Backgammons, 0));
			var avgDuration = AverageDuration(matches);
			var wAvgPipesLeft = StatsAggregator.WeightedAverage(matches, m => m.AvgPipesLeft, m => m.Length);
			var wAvgDoubleDices = StatsAggregator.WeightedAverage(matches, m => m.AvgDoubleDices, m => m.Length);
			var wAvgTurns = StatsAggregator.WeightedAverage(matches, m => m.AvgTurns, m => m.Length);
			var wAvgDoubles = StatsAggregator.WeightedAverage(matches, m => m.AvgDoubles, m => m.Length);
			var wAvgDuration = StatsAggregator.WeightedAverage(matches, m => m.AvgDuration, m => m.Length);

			var playerStatsItem = new PlayerStatsItem
			{
				PlayerId = playerId,
				Variant = variant,
				Modus = modus,
				Type = type,
				MatchesPlayed = matchesPlayed,
				MatchesWon = matchesWon,
				MatchesLost = matchesLost,
				WinRate = winRate,
				WinStreak = currentStreak,
				LongestWinStreak = longestStreak,
				TotalPlayTime = totalPlayTime,
				LastMatch = lastMatch,
				MatchesLast7 = matchesLast7,
				MatchesLast30 = matchesLast30,
				AvgGammons = avgGammons,
				AvgBackgammons = avgBackgammons,
				AvgDuration = avgDuration,
				WAvgPipesLeft = wAvgPipesLeft,
				WAvgDoubleDices = wAvgDoubleDices,
				WAvgTurns = wAvgTurns,
				WAvgDoubles = wAvgDoubles,
				WAvgDuration = wAvgDuration
			};
			return playerStatsItem;
		}

		private static TimeSpan SumDurations(IEnumerable<MatchItem> matches)
		{
			var totalTicks = matches
				.Where(match => match.Duration >= TimeSpan.Zero)
				.Sum(match => (decimal)match.Duration.Ticks);

			return TimeSpan.FromTicks(ToTicks(totalTicks));
		}

		private static TimeSpan AverageDuration(IEnumerable<MatchItem> matches)
		{
			var durations = matches
				.Where(match => match.Duration >= TimeSpan.Zero)
				.Select(match => (decimal)match.Duration.Ticks)
				.ToList();

			if (durations.Count == 0)
				return TimeSpan.Zero;

			return TimeSpan.FromTicks(ToTicks(durations.Sum() / durations.Count));
		}

		private static long ToTicks(decimal ticks)
		{
			if (ticks >= TimeSpan.MaxValue.Ticks)
				return TimeSpan.MaxValue.Ticks;
			if (ticks <= TimeSpan.MinValue.Ticks)
				return TimeSpan.MinValue.Ticks;

			return decimal.ToInt64(decimal.Truncate(ticks));
		}
	}
}
