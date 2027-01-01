using System.Text.Json;
using System.Text.Json.Serialization;

namespace splitzy_dotnet.Extensions
{
    /// <summary>Refuses text with a zero character (400): PostgreSQL can't store it or search for it.</summary>
    public class StorableTextConverter : JsonConverter<string>
    {
        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var text = reader.GetString();
            return text?.Contains('\0') == true ? throw new JsonException("Text can't contain a zero character.") : text;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }
}
