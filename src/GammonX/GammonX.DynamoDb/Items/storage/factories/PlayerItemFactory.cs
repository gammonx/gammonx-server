using Amazon.DynamoDBv2.Model;

using GammonX.Models.Helpers;

namespace GammonX.DynamoDb.Items
{
    // <inheritdoc />
    public class PlayerItemFactory : IItemFactory<PlayerItem>
    {
        // <inheritdoc />
        public string PKFormat => StorageKeyFormats.PlayerPartition;

        // <inheritdoc />
        public string SKFormat => StorageKeyFormats.Profile;

        // <inheritdoc />
        public string SKPrefix => StorageKeyFormats.Profile;

        // <inheritdoc />
        public string GSI1PKFormat => throw new InvalidOperationException("Global search index not applicable for this item type");

        // <inheritdoc />
        public string GSI1SKFormat => throw new InvalidOperationException("Global search index not applicable for this item type");

        // <inheritdoc />
        public string GSI1SKPrefix => throw new InvalidOperationException("Global search index not applicable for this item type");

        // <inheritdoc />
        public PlayerItem CreateItem(Dictionary<string, AttributeValue> item)
        {
            return new PlayerItem
            {
                Id = Guid.Parse(item["Id"].S),
                UserName = item["Username"].S,
                CreatedAt = DateTimeHelper.ParseUtc(item["CreatedAt"].S)
            };
        }

        // <inheritdoc />
        public Dictionary<string, AttributeValue> CreateItem(PlayerItem item)
        {
            var itemDict = new Dictionary<string, AttributeValue>
            {
                { KeyAttributes.PK, new AttributeValue(item.PK) },
                { KeyAttributes.SK, new AttributeValue(item.SK) },
                { "Id", new AttributeValue(item.Id.ToString("D")) },
                { "ItemType", new AttributeValue(item.ItemType) },
                { "Username", new AttributeValue(item.UserName) },
                { "CreatedAt", new AttributeValue { S = DateTimeHelper.FormatUtc(item.CreatedAt) } }
            };
            return itemDict;
        }
    }
}
