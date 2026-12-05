using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Payments
{
    /// <summary>
    /// Платёжная система. Регистрация в боте: services.AddPaymentProvider&lt;YooKassaProvider&gt;()
    /// Для ТГ и ВК могут быть разные провайдеры — см. IsSupported.
    /// </summary>
    public interface IPaymentProvider
    {
        /// <summary> Уникальный ключ, пишется в платёж и подписку </summary>
        string Key { get; }

        /// <summary> Текст кнопки выбора способа оплаты </summary>
        string Title { get; }

        bool IsEnabled { get; }

        /// <summary> Умеет ли провайдер рекуррентные списания (тогда у подписки AutoRenew = true) </summary>
        bool SupportsRecurring { get; }

        bool IsSupported(EMessenger messenger);

        /// <summary>
        /// Создать платёж у провайдера. Вернуть либо ссылку на оплату (Url),
        /// либо рум, куда отправить юзера (RedirectRoom), как делает TestPaymentProvider.
        /// </summary>
        Task<PaymentStartResult> CreatePaymentAsync(PaymentModel payment, BotUserModel user, TariffConfig tariff, CancellationToken ct = default);

        /// <summary> Проверить статус (кнопка "Проверить оплату"). Если провайдер шлёт вебхуки — можно просто вернуть payment.Status </summary>
        Task<EPaymentStatus> CheckPaymentAsync(PaymentModel payment, CancellationToken ct = default);

        /// <summary> Отключить автопродление у провайдера. Доступ у юзера остаётся до PaidUntil </summary>
        Task CancelSubscriptionAsync(SubscriptionModel subscription, CancellationToken ct = default);
    }

    public class PaymentStartResult
    {
        public long PaymentId { get; set; }

        /// <summary> Ссылка на оплату </summary>
        public string? Url { get; set; }

        /// <summary> Или рум, куда перекинуть юзера (контекст: PaymentRoomData) </summary>
        public string? RedirectRoom { get; set; }

        /// <summary> id платежа у провайдера </summary>
        public string? ProviderPaymentId { get; set; }

        /// <summary> Не получилось создать платёж (провайдер упал). Платёж помечен Failed. Текст для юзера </summary>
        public string? Error { get; set; }

        public bool IsSuccess => string.IsNullOrEmpty(Error);
    }

    /// <summary> Контекст для рума оплаты </summary>
    public class PaymentRoomData
    {
        public long PaymentId { get; set; }
    }
}
