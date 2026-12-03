using Amazon.DynamoDBv2.Model;

using System.Globalization;

using GammonX.Models.Enums;
using GammonX.Models.Helpers;

namespace GammonX.DynamoDb.Items
{
	// <inheritdoc />
	public class GameItemFactory : IItemFactory<GameItem>
	{
		// <inheritdoc />
		public string PKFormat => StorageKeyFormats.MatchPartition;

		// <inheritdoc />
		public string SKPrefix => StorageKeyFormats.GamePrefix;

		// <inheritdoc />
		public string SKFormat => StorageKeyFormats.GameDetails;

		// <inheritdoc />
		public string GSI1PKFormat => StorageKeyFormats.PlayerPartition;

		/// <summary>
		/// Format for GSI1SK like 'GAME#{GameModus}#{WON|LOST|NOTFINISHED#{PlayerId}'.
		/// </summary>
		public string GSI1SKFormat => StorageKeyFormats.GameIndex;

		// <inheritdoc />
		public string GSI1SKPrefix => StorageKeyFormats.GamePrefix;

		// <inheritdoc />
		public GameItem CreateItem(Dictionary<string, AttributeValue> item)
		{
			int? doublingCubeValue = null;
			if (item.TryGetValue("DoublingCubeValue", out var cubeAttribute) && cubeAttribute.NULL != true)
			{
				var value = string.IsNullOrWhiteSpace(cubeAttribute.N) ? cubeAttribute.S : cubeAttribute.N;
				if (!string.IsNullOrWhiteSpace(value))
					doublingCubeValue = int.Parse(value, CultureInfo.InvariantCulture);
			}

			var gameItem = new GameItem
			{
				Id = Guid.Parse(item["Id"].S),
				PlayerId = Guid.Parse(item["PlayerId"].S),
                MatchId = Guid.Parse(item["MatchId"].S),
				Points = int.Parse(item["Points"].N, CultureInfo.InvariantCulture),
				Length = int.Parse(item["Length"].N, CultureInfo.InvariantCulture),
				Modus = Enum.Parse<GameModus>(item["Modus"].S, true),
				StartedAt = DateTimeHelper.ParseUtc(item["StartedAt"].S),
				EndedAt = DateTimeHelper.ParseUtc(item["EndedAt"].S),
				Result = Enum.Parse<GameResult>(item["Result"].S, true),
				DiceDoubles = int.Parse(item["DiceDoubles"].N, CultureInfo.InvariantCulture),
				DoublingCubeValue = doublingCubeValue,
				Duration = DateTimeHelper.ParseDurationTicks(item["Duration"].N),
				PipesLeft = int.Parse(item["PipesLeft"].N, CultureInfo.InvariantCulture)
			};
			return gameItem;
		}

		// <inheritdoc />
		public Dictionary<string, AttributeValue> CreateItem(GameItem item)
		{
			var modusStr = item.Modus.ToString();
			var resultStr = item.Result.ToString();
			var itemDict = new Dictionary<string, AttributeValue>
			{
				{ KeyAttributes.PK, new AttributeValue(item.PK) },
				{ KeyAttributes.SK, new AttributeValue(item.SK) },
				{ KeyAttributes.GSI1PK, new AttributeValue(item.GSI1PK) },
				{ KeyAttributes.GSI1SK, new AttributeValue(item.GSI1SK) },
				{ "ItemType", new AttributeValue(item.ItemType) },
				{ "Id", new AttributeValue(item.Id.ToString("D")) },
				{ "PlayerId", new AttributeValue(item.PlayerId.ToString("D")) },
                { "MatchId", new AttributeValue(item.MatchId.ToString("D")) },
				{ "Points", new AttributeValue() { N = item.Points.ToString(CultureInfo.InvariantCulture) } },
				{ "Length", new AttributeValue() { N = item.Length.ToString(CultureInfo.InvariantCulture) } },
				{ "Modus", new AttributeValue(modusStr) },
				{ "StartedAt", new AttributeValue { S = DateTimeHelper.FormatUtc(item.StartedAt) } },
				{ "EndedAt", new AttributeValue { S = DateTimeHelper.FormatUtc(item.EndedAt) } },
				{ "Result", new AttributeValue(resultStr) },
				{ "DiceDoubles", new AttributeValue { N = item.DiceDoubles.ToString(CultureInfo.InvariantCulture) } },
				{ "DoublingCubeValue", item.DoublingCubeValue.HasValue
					? new AttributeValue { N = item.DoublingCubeValue.Value.ToString(CultureInfo.InvariantCulture) }
					: new AttributeValue { NULL = true } },
				{ "Duration", new AttributeValue { N = DateTimeHelper.FormatDurationTicks(item.Duration) } },
				{ "PipesLeft", new AttributeValue { N = item.PipesLeft.ToString(CultureInfo.InvariantCulture) } }
			};
			return itemDict;
		}
	}
}
