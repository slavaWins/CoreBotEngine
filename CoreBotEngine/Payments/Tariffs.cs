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

        /// <summary>
        /// Уровень подписки, который даёт тариф: Plan1 | Plan2 | Plan3. В румах — HasPlan(ESubscriptionPlan.Plan2).
        /// Не задан — проставится по порядку тарифов (первый — Plan1, второй — Plan2...), в лог уйдёт предупреждение.
        /// </summary>
        public ESubscriptionPlan Plan { get; set; } = ESubscriptionPlan.None;

        public string PriceText => MoneyFormat.Format(Price, Currency);
    }

    public class TariffCatalog
    {
        public const string FreeKey = "free";
        public const string FreeTitle = "Бесплатный";

        public IReadOnlyList<TariffConfig> All { get; }

        public TariffCatalog(BotEngineSettings settings)
        {
            All = settings.Tariffs
                .Where(x => !string.IsNullOrWhiteSpace(x.Key) && x.Key != FreeKey)
                .OrderBy(x => x.Order)
                .ThenBy(x => x.Price)
                .ToList();

            for (var i = 0; i < All.Count; i++)
            {
                var t = All[i];
                if (t.Plan == ESubscriptionPlan.None)
                {
                    t.Plan = (ESubscriptionPlan)Math.Min(i + 1, (int)ESubscriptionPlan.Plan3);
                    Log.Warning("[Tariffs] tariff {Key} has no Plan, using {Plan}. Set Bot:Tariffs:N:Plan", t.Key, t.Plan);
                }
                else if (t.Plan > ESubscriptionPlan.Plan3)
                {
                    t.Plan = ESubscriptionPlan.Plan3;
                }
            }
        }

        public TariffConfig? Get(string? key) =>
            All.FirstOrDefault(x => string.Equals(x.Key, key, StringComparison.OrdinalIgnoreCase));

        /// <summary> Первый (по Order) тариф с таким уровнем </summary>
        public TariffConfig? ByPlan(ESubscriptionPlan plan) => All.FirstOrDefault(x => x.Plan == plan);

        /// <summary>
        /// Уровень подписки по ключу тарифа. free/пусто — None.
        /// Тарифа уже нет в конфиге, а подписка оплачена — Plan1 (не отбираем доступ у заплатившего).
        /// </summary>
        public ESubscriptionPlan PlanOf(string? key)
        {
            if (string.IsNullOrEmpty(key) || key == FreeKey) return ESubscriptionPlan.None;
            return Get(key)?.Plan ?? ESubscriptionPlan.Plan1;
        }

        public string Title(string? key)
        {
            if (string.IsNullOrEmpty(key) || key == FreeKey) return FreeTitle;
            return Get(key)?.Title ?? key;
        }

        /// <summary> Название уровня: None — "Бесплатный", иначе название первого тарифа этого уровня </summary>
        public string Title(ESubscriptionPlan plan) =>
            plan == ESubscriptionPlan.None ? FreeTitle : ByPlan(plan)?.Title ?? plan.ToString();
    }
}
