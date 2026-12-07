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

        /// <summary> Можно ли оплатить этим способом такой тариф (лимиты суммы, срок) </summary>
        bool IsSupportedTariff(TariffConfig tariff) => true;

        /// <summary>
        /// Не null — автопродление из бота не отключить, юзер делает это у провайдера сам. Текст с инструкцией:
        /// "💳 Подписка" покажет его вместо подтверждения отмены.
        /// </summary>
        string? ManualCancelText => null;

        /// <summary>
        /// Провайдер сам присылает событие о продлении: сколько ждать его после окончания срока, прежде чем закрыть подписку.
        /// Доступ на это время сохраняется. Ноль — закрываем сразу.
        /// </summary>
        TimeSpan RenewalGrace => TimeSpan.Zero;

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

        /// <summary> Подсказка на экране оплаты: что нажать, какую сумму указать </summary>
        public string? Hint { get; set; }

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
