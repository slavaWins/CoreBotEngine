using CoreBotEngine.Commons;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Payments
{
    public class PaymentService(
        PaymentRepository payments,
        SubscriptionService subscriptions,
        IEnumerable<IPaymentProvider> providers,
        TariffCatalog tariffs,
        BotNotifier notifier)
    {
        /// <summary> Доступные способы оплаты для мессенджера юзера </summary>
        public IEnumerable<IPaymentProvider> ProvidersFor(EMessenger messenger)
            => providers.Where(p => p.IsEnabled && p.IsSupported(messenger));

        public IPaymentProvider? GetProvider(string? key) => providers.FirstOrDefault(p => p.Key == key);

        public Task<PaymentModel?> GetAsync(long paymentId, CancellationToken ct = default)
            => payments.GetDbSet().FirstOrDefaultAsync(x => x.Id == paymentId, ct);

        /// <summary> Для вебхуков провайдера </summary>
        public Task<PaymentModel?> FindByProviderIdAsync(string providerKey, string providerPaymentId, CancellationToken ct = default)
            => payments.GetDbSet().FirstOrDefaultAsync(x => x.ProviderKey == providerKey && x.ProviderPaymentId == providerPaymentId, ct);

        public async Task<PaymentStartResult> StartAsync(BotUserModel user, TariffConfig tariff, IPaymentProvider provider, CancellationToken ct = default)
        {
            var payment = new PaymentModel
            {
                BotUserId = user.Id,
                TariffKey = tariff.Key,
                Amount = tariff.Price,
                Currency = tariff.Currency,
                Days = tariff.Days,
                ProviderKey = provider.Key,
                Status = EPaymentStatus.Pending,
            };

            await payments.CreateAsync(payment);

            var result = await provider.CreatePaymentAsync(payment, user, tariff, ct);
            result.PaymentId = payment.Id;

            if (!string.IsNullOrEmpty(result.ProviderPaymentId))
            {
                payment.ProviderPaymentId = result.ProviderPaymentId;
                await payments.UpdateAsync(payment);
            }

            Log.Information("[Payments] #{Id} started: user #{UserId}, {Tariff}, {Amount} {Currency}, {Provider}",
                payment.Id, user.Id, tariff.Key, tariff.Price, tariff.Currency, provider.Key);

            return result;
        }

        /// <summary>
        /// Платёж прошёл -> продлить/выдать подписку. Идемпотентно (повторный вебхук ничего не сломает).
        /// notifyUser — отправить юзеру сообщение (когда подтверждение пришло не из диалога, а вебхуком).
        /// </summary>
        public async Task<SubscriptionModel?> ConfirmAsync(long paymentId, string? providerPaymentId = null, bool notifyUser = true, CancellationToken ct = default)
        {
            var payment = await GetAsync(paymentId, ct);
            if (payment == null) return null;

            if (payment.Status == EPaymentStatus.Succeeded)
            {
                return await subscriptions.GetActiveAsync(payment.BotUserId, ct);
            }

            payment.Status = EPaymentStatus.Succeeded;
            payment.PaidAt = DateTime.UtcNow;
            if (!string.IsNullOrEmpty(providerPaymentId)) payment.ProviderPaymentId = providerPaymentId;
            await payments.UpdateAsync(payment);

            var provider = GetProvider(payment.ProviderKey);
            var sub = await subscriptions.ActivateAsync(payment, provider?.SupportsRecurring ?? false, ct);

            Log.Information("[Payments] #{Id} succeeded, sub #{SubId} until {PaidUntil}", payment.Id, sub.Id, sub.PaidUntil);

            if (notifyUser)
            {
                await notifier.SendTextAsync(payment.BotUserId,
                    $"✅ Оплата получена!\nТариф «{tariffs.Title(payment.TariffKey)}» активен до {BotTime.FormatDate(sub.PaidUntil)}", ct);
            }

            return sub;
        }

        public async Task<EPaymentStatus> CheckAsync(long paymentId, CancellationToken ct = default)
        {
            var payment = await GetAsync(paymentId, ct);
            if (payment == null) return EPaymentStatus.Failed;
            if (payment.Status != EPaymentStatus.Pending) return payment.Status;

            var provider = GetProvider(payment.ProviderKey);
            if (provider == null) return payment.Status;

            var status = await provider.CheckPaymentAsync(payment, ct);

            if (status == EPaymentStatus.Succeeded)
            {
                await ConfirmAsync(payment.Id, null, notifyUser: false, ct);
            }
            else if (status is EPaymentStatus.Canceled or EPaymentStatus.Failed)
            {
                payment.Status = status;
                await payments.UpdateAsync(payment);
            }

            return status;
        }

        public Task CancelPaymentAsync(long paymentId, CancellationToken ct = default)
            => SetFinalStatusAsync(paymentId, EPaymentStatus.Canceled, ct);

        public Task FailPaymentAsync(long paymentId, CancellationToken ct = default)
            => SetFinalStatusAsync(paymentId, EPaymentStatus.Failed, ct);

        private async Task SetFinalStatusAsync(long paymentId, EPaymentStatus status, CancellationToken ct)
        {
            var payment = await GetAsync(paymentId, ct);
            if (payment == null || payment.Status != EPaymentStatus.Pending) return;

            payment.Status = status;
            await payments.UpdateAsync(payment);
        }
    }
}
