using CoreBotEngine.Data.Models;

namespace CoreBotEngine.Payments
{
    /// <summary>
    /// Платёжка, статус которой бот узнаёт сам — опросом по таймеру (PaymentPollingWorker), а не вебхуком.
    /// Нужна, когда бот закрыт снаружи и банк не может до него достучаться.
    /// </summary>
    public interface IPollingPaymentProvider : IPaymentProvider
    {
        /// <summary> Как часто спрашивать статус </summary>
        TimeSpan PollInterval { get; }

        /// <summary> Сколько живёт ссылка на оплату. После неё + запас неоплаченный платёж закрывается </summary>
        TimeSpan PaymentLifetime { get; }

        /// <summary>
        /// Отменить платёж у провайдера (юзер нажал "Отменить") — чтобы старой ссылкой нельзя было заплатить.
        /// Вернуть: Succeeded — юзер успел оплатить, отменять нельзя; Canceled/Failed — платёж закрыт;
        /// Pending — отменить не удалось (нет связи), платёж продолжат проверять до конца жизни ссылки.
        /// </summary>
        Task<EPaymentStatus> CancelAtProviderAsync(PaymentModel payment, CancellationToken ct = default);
    }
}
