using CoreBotEngine.Messengers;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoreBotEngine.Payments.VkDonut
{
    public static class VkDonutEventTypes
    {
        public const string Prefix = "donut_";

        public const string Create = "donut_subscription_create";
        public const string Prolonged = "donut_subscription_prolonged";
        public const string Cancelled = "donut_subscription_cancelled";
        public const string Expired = "donut_subscription_expired";
        public const string PriceChanged = "donut_subscription_price_changed";
    }

    /// <summary> Событие сообщества из Long Poll: { "type", "event_id", "object": { "user_id", "amount", ... } } </summary>
    public class VkDonutEvent
    {
        public string Type { get; init; } = "";

        /// <summary> Уникальный id события — по нему не засчитываем один донат дважды </summary>
        public string EventId { get; init; } = "";

        public long UserId { get; init; }

        /// <summary> Сколько заплатил юзер, ₽ (с комиссией ВК) </summary>
        public decimal Amount { get; init; }

        public decimal AmountOld { get; init; }
        public decimal AmountNew { get; init; }

        /// <summary> Доплата при смене уровня </summary>
        public decimal AmountDiff { get; init; }

        public string Raw { get; init; } = "";

        /// <summary> null — не похоже на событие </summary>
        public static VkDonutEvent? Parse(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;

            try
            {
                if (JsonNode.Parse(json) is not JsonObject root) return null;

                var type = root["type"].Str();
                if (string.IsNullOrEmpty(type)) return null;

                var obj = root["object"] as JsonObject;
                var eventId = root["event_id"].Str();
                var userId = obj?["user_id"].Long() ?? 0;

                return new VkDonutEvent
                {
                    Type = type,
                    EventId = string.IsNullOrEmpty(eventId) ? Guid.NewGuid().ToString("N") : eventId,
                    UserId = userId > 0 ? userId : obj?["from_id"].Long() ?? 0,
                    Amount = Money(obj?["amount"]),
                    AmountOld = Money(obj?["amount_old"]),
                    AmountNew = Money(obj?["amount_new"]),
                    AmountDiff = Money(obj?["amount_diff"]),
                    Raw = root.ToJsonString(JsonNodeHelper.Options),
                };
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static decimal Money(JsonNode? node) =>
            decimal.TryParse(node.Str(), NumberStyles.Float, CultureInfo.InvariantCulture, out var r) ? r : 0;
    }

    /// <summary> Последние события сообщества (кроме сообщений) — для VkDonutTestRoom. Только в памяти </summary>
    public class VkDonutJournal
    {
        private const int MaxItems = 30;

        private readonly LinkedList<Entry> _items = new();

        public record Entry(DateTime At, VkDonutEvent Event, string Result);

        public void Add(VkDonutEvent ev, string result)
        {
            lock (_items)
            {
                _items.AddFirst(new Entry(DateTime.UtcNow, ev, result));
                if (_items.Count > MaxItems) _items.RemoveLast();
            }
        }

        /// <summary> Новые — первыми </summary>
        public List<Entry> Last(int take)
        {
            lock (_items) return _items.Take(take).ToList();
        }
    }
}
