using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace CoreBotEngine.Messengers
{
    public static class JsonNodeHelper
    {
        public static readonly JsonSerializerOptions Options = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

        /// <summary> Значение узла строкой: строки без кавычек, числа как есть </summary>
        public static string? Str(this JsonNode? node)
        {
            if (node == null) return null;
            if (node is JsonValue v && v.GetValueKind() == JsonValueKind.String) return v.GetValue<string>();
            return node.ToJsonString();
        }

        public static long Long(this JsonNode? node, long def = 0)
        {
            var s = node.Str();
            return long.TryParse(s, out var r) ? r : def;
        }
    }
}
