using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;
using CoreBotEngine.Messengers.Vk;

namespace CoreBotEngine.Payments.VkDonut
{
    /// <summary>
    /// VK Донат, "Регулярная поддержка". Юзер оформляет её на странице сообщества, дальше ВК списывает сам.
    /// Оплату, продление и отмену присылает Long Poll (VkDonutService). Отменить из бота нельзя — API для этого нет.
    /// </summary>
    public class VkDonutRegularProvider(VkDonutSettings settings, VkClient vk, TariffCatalog tariffs) : IPaymentProvider
    {
        public const string ProviderKey = "vk_donut";

        /// <summary> Границы цены уровня в VK Донат, ₽ </summary>
        public const decimal MinPrice = 50;
        public const decimal MaxPrice = 10000;

        public string Key => ProviderKey;

        public string Title => settings.Regular.Title;

        public bool IsEnabled => settings.IsRegularActive && vk.IsEnabled;

        public bool SupportsRecurring => true;

        public bool IsSupported(EMessenger messenger) => messenger == EMessenger.Vk;

        /// <summary> VK Донат всегда даёт максимальный тариф, поэтому предлагаем его только для этого тарифа </summary>
        public bool IsSupportedTariff(TariffConfig tariff) => ReferenceEquals(tariff, TopTariff(tariffs.All));

        /// <summary>
        /// Тариф, который даёт VK Донат при любой сумме: максимальный из месячных (ВК списывает раз в 30 дней).
        /// Уровни не различаем, поэтому цена в ВК должна быть как у этого тарифа.
        /// </summary>
        public static TariffConfig? TopTariff(IEnumerable<TariffConfig> list) =>
            list.Where(IsMonthlyTariff).OrderByDescending(x => x.Plan).ThenByDescending(x => x.Price).FirstOrDefault();

        public static bool IsMonthlyTariff(TariffConfig tariff) =>
            VkDonutService.IsRub(tariff) && tariff.Days is >= 28 and <= 31 && tariff.Price is >= MinPrice and <= MaxPrice;

        public string? ManualCancelText =>
            "Подписка оформлена через VK Донат, отменить её можно только в самом ВК:\n"
            + "https://vk.com/settings?act=payments → «Подписки» → «Управление».\n\n"
            + "Бот увидит отмену сам. Доступ сохранится до конца оплаченного срока.";

        public async Task<PaymentStartResult> CreatePaymentAsync(PaymentModel payment, BotUserModel user, TariffConfig tariff, CancellationToken ct = default)
            => new()
            {
                Url = await vk.GetDonutUrlAsync(ct),
                Hint = $"Оформите поддержку сообщества — в боте откроется тариф «{tariff.Title}». Точную цену покажет ВК.",
            };

        // статус меняет событие из Long Poll
        public Task<EPaymentStatus> CheckPaymentAsync(PaymentModel payment, CancellationToken ct = default) => Task.FromResult(payment.Status);

        public Task CancelSubscriptionAsync(SubscriptionModel subscription, CancellationToken ct = default) => Task.CompletedTask;

        /// <summary> Списание и событие о нём приходят не минута в минуту </summary>
        public TimeSpan RenewalGrace => TimeSpan.FromDays(1);
    }
}
