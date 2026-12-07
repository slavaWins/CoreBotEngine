using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;
using CoreBotEngine.Payments;

namespace CoreBotEngine.Tests
{
    public class FakePollingProvider : IPollingPaymentProvider
    {
        public string Key => "fake";
        public string Title => "Fake";
        public bool IsEnabled { get; set; } = true;
        public bool SupportsRecurring { get; set; }
        public TimeSpan PollInterval => TimeSpan.FromSeconds(5);
        public TimeSpan PaymentLifetime => TimeSpan.FromMinutes(15);

        public EPaymentStatus CheckResult { get; set; } = EPaymentStatus.Pending;
        public EPaymentStatus CancelResult { get; set; } = EPaymentStatus.Canceled;

        public bool ThrowOnCreate { get; set; }
        public bool ThrowOnCancel { get; set; }

        public int CancelSubscriptionCalls { get; private set; }

        public bool IsSupported(EMessenger messenger) => messenger == EMessenger.Telegram;

        public Task<PaymentStartResult> CreatePaymentAsync(PaymentModel payment, BotUserModel user, TariffConfig tariff, CancellationToken ct = default)
        {
            if (ThrowOnCreate) throw new InvalidOperationException("банк упал");
            return Task.FromResult(new PaymentStartResult { Url = "https://pay.example/1", ProviderPaymentId = "ext-" + payment.Id });
        }

        public Task<EPaymentStatus> CheckPaymentAsync(PaymentModel payment, CancellationToken ct = default) => Task.FromResult(CheckResult);

        public Task<EPaymentStatus> CancelAtProviderAsync(PaymentModel payment, CancellationToken ct = default)
        {
            if (ThrowOnCancel) throw new InvalidOperationException("банк упал");
            return Task.FromResult(CancelResult);
        }

        public Task CancelSubscriptionAsync(SubscriptionModel subscription, CancellationToken ct = default)
        {
            CancelSubscriptionCalls++;
            if (ThrowOnCancel) throw new InvalidOperationException("банк упал");
            return Task.CompletedTask;
        }
    }
}
