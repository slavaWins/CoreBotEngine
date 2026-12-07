using System.Globalization;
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

        /// <summary> Целое число. ВК в некоторых событиях присылает id дробным (44848018.0) — тоже понимаем </summary>
        public static long Long(this JsonNode? node, long def = 0)
        {
            var s = node.Str();
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var r)) return r;

            if (!decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return def;
            if (d != decimal.Truncate(d) || d < long.MinValue || d > long.MaxValue) return def;

            return (long)d;
        }
    }
}
