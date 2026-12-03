using System.Text.Json;
using System.Text.Json.Serialization;

namespace GammonX.Models.Contracts;

internal sealed class SessionPayloadConverter<T> : JsonConverter<T> where T : class
{
    /// <inheritdoc />
    public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.String || !reader.TryGetBytesFromBase64(out var bytes))
        {
            throw new JsonException("Expected a base64-encoded session payload.");
        }

        return JsonSerializer.Deserialize<T>(bytes, JsonSerializerOptions.Web)
            ?? throw new JsonException("Expected a session payload.");
    }

    /// <inheritdoc />
    public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
    {
        writer.WriteBase64StringValue(JsonSerializer.SerializeToUtf8Bytes(value, JsonSerializerOptions.Web));
    }
}
