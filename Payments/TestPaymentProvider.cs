using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;
using CoreBotEngine.Rooms;

namespace CoreBotEngine.Payments
{
    /// <summary>
    /// Тестовая платёжка: ничего не списывает, отправляет юзера в TestPaymentRoom,
    /// где он жмёт "Оплатить" / "Ошибка оплаты". Работает и в ТГ, и в ВК.
    /// Выключается Bot:Payments:TestEnabled = false.
    /// </summary>
    public class TestPaymentProvider(BotEngineSettings settings) : IPaymentProvider
    {
        public const string ProviderKey = "test";

        public string Key => ProviderKey;

        public string Title => "🧪 Тестовая оплата";

        public bool IsEnabled => settings.Payments.TestEnabled;

        // Эмулируем рекуррент, чтобы проверять сценарий отмены подписки
        public bool SupportsRecurring => true;

        public bool IsSupported(EMessenger messenger) => true;

        public Task<PaymentStartResult> CreatePaymentAsync(PaymentModel payment, BotUserModel user, TariffConfig tariff, CancellationToken ct = default)
        {
            return Task.FromResult(new PaymentStartResult
            {
                RedirectRoom = nameof(TestPaymentRoom),
                ProviderPaymentId = "test_" + Guid.NewGuid().ToString("N")[..12],
            });
        }

        public Task<EPaymentStatus> CheckPaymentAsync(PaymentModel payment, CancellationToken ct = default)
            => Task.FromResult(payment.Status);

        public Task CancelSubscriptionAsync(SubscriptionModel subscription, CancellationToken ct = default)
        {
            Log.Information("[TestPayment] cancel recurring for sub #{Id} ({ProviderSubId}) — запрос отправлен (эмуляция)",
                subscription.Id, subscription.ProviderSubscriptionId);
            return Task.CompletedTask;
        }
    }
}
