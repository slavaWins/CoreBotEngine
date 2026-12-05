using CoreBotEngine.Commons;
using CoreBotEngine.Configs;

namespace CoreBotEngine.Payments
{
    /// <summary> Платный тариф из appsettings (Bot:Tariffs) </summary>
    public class TariffConfig
    {
        /// <summary> Ключ для проверок в румах: HasTariff("pro") </summary>
        public string Key { get; set; } = "";

        public string Title { get; set; } = "";

        public string Description { get; set; } = "";

        public decimal Price { get; set; }

        public string Currency { get; set; } = "RUB";

        public int Days { get; set; } = 30;

        public int Order { get; set; }

        public string PriceText => MoneyFormat.Format(Price, Currency);
    }

    public class TariffCatalog(BotEngineSettings settings)
    {
        public const string FreeKey = "free";
        public const string FreeTitle = "Бесплатный";

        public IReadOnlyList<TariffConfig> All { get; } = settings.Tariffs
            .Where(x => !string.IsNullOrWhiteSpace(x.Key) && x.Key != FreeKey)
            .OrderBy(x => x.Order)
            .ThenBy(x => x.Price)
            .ToList();

        public TariffConfig? Get(string? key) =>
            All.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));

        public string Title(string? key)
        {
            if (string.IsNullOrEmpty(key) || key == FreeKey) return FreeTitle;
            return Get(key)?.Title ?? key;
        }
    }
}
