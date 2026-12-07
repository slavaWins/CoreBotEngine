using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;

namespace CoreBotEngine.Payments
{
    public class SubscriptionService(SubscriptionRepository subs, IEnumerable<IPaymentProvider> providers, BotPlayerCache cache)
    {
        private static bool IsAlive(ESubscriptionStatus s) => s == ESubscriptionStatus.Active || s == ESubscriptionStatus.Canceled;

        /// <summary>
        /// Подписка, дающая доступ сейчас (активная или отменённая, но ещё оплаченная).
        /// Через кэш (BotPlayerCache): любое сохранение подписки через EF сбрасывает его само.
        /// </summary>
        public async Task<SubscriptionModel?> GetActiveAsync(long botUserId, CancellationToken ct = default)
        {
            if (cache.TryGetSubscription(botUserId, out var cached)) return cached;

            var version = cache.Version(botUserId);
            var now = DateTime.UtcNow;
            var sub = await subs.GetDbSet().AsNoTracking()
                .Where(x => x.BotUserId == botUserId
                    && (x.Status == ESubscriptionStatus.Active || x.Status == ESubscriptionStatus.Canceled)
                    && x.PaidUntil > now)
                .OrderByDescending(x => x.PaidUntil)
                .FirstOrDefaultAsync(ct);

            cache.PutLoadedSubscription(botUserId, sub, version);
            return sub;
        }

        /// <summary> То же, но мимо кэша — сразу из БД (после оплаты/отмены) </summary>
        public Task<SubscriptionModel?> GetActiveFreshAsync(long botUserId, CancellationToken ct = default)
        {
            cache.CleanSubscription(botUserId);
            return GetActiveAsync(botUserId, ct);
        }

        private Task<SubscriptionModel?> GetActiveTrackedAsync(long botUserId, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            return subs.GetDbSet()
                .Where(x => x.BotUserId == botUserId
                    && (x.Status == ESubscriptionStatus.Active || x.Status == ESubscriptionStatus.Canceled)
                    && x.PaidUntil > now)
                .OrderByDescending(x => x.PaidUntil)
                .FirstOrDefaultAsync(ct);
        }

        /// <summary>
        /// Успешный платёж -> подписка.
        /// Тот же тариф — продлеваем от текущей даты окончания. Другой тариф — старую закрываем, новая с сегодня.
        /// </summary>
        public async Task<SubscriptionModel> ActivateAsync(PaymentModel payment, bool autoRenew, CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            var current = await GetActiveTrackedAsync(payment.BotUserId, ct);

            if (current != null && string.Equals(current.TariffKey, payment.TariffKey, StringComparison.OrdinalIgnoreCase))
            {
                current.PaidUntil = (current.PaidUntil > now ? current.PaidUntil : now).AddDays(payment.Days);
                current.Status = ESubscriptionStatus.Active;
                current.CanceledAt = null;
                current.AutoRenew = autoRenew;
                current.ProviderKey = payment.ProviderKey;
                if (payment.ProviderPaymentId != null) current.ProviderSubscriptionId = payment.ProviderPaymentId;

                await subs.UpdateAsync(current);
                return current;
            }

            if (current != null)
            {
                current.Status = ESubscriptionStatus.Expired;
                await subs.UpdateAsync(current);
            }

            var sub = new SubscriptionModel
            {
                BotUserId = payment.BotUserId,
                TariffKey = payment.TariffKey,
                Status = ESubscriptionStatus.Active,
                PaidUntil = now.AddDays(payment.Days),
                ProviderKey = payment.ProviderKey,
                ProviderSubscriptionId = payment.ProviderPaymentId,
                AutoRenew = autoRenew,
            };

            await subs.CreateAsync(sub);
            return sub;
        }

        /// <summary>
        /// Отмена юзером: доступ остаётся до PaidUntil, у провайдера отключаем автопродление.
        /// </summary>
        public async Task<SubscriptionModel?> CancelAsync(long botUserId, CancellationToken ct = default)
        {
            var current = await GetActiveTrackedAsync(botUserId, ct);
            if (current == null || current.Status != ESubscriptionStatus.Active) return current;

            current.Status = ESubscriptionStatus.Canceled;
            current.AutoRenew = false;
            current.CanceledAt = DateTime.UtcNow;
            await subs.UpdateAsync(current);

            var provider = providers.FirstOrDefault(x => x.Key == current.ProviderKey);
            if (provider != null)
            {
                try
                {
                    await provider.CancelSubscriptionAsync(current, ct);
                }
                catch (Exception ex)
                {
                    // подписку у себя уже отменили, ошибку провайдера видно в логах
                    Log.Error(ex, "[Subscriptions] provider {Provider} cancel failed for sub #{Id}", current.ProviderKey, current.Id);
                }
            }

            Log.Information("[Subscriptions] user #{UserId} canceled sub #{Id}, access until {PaidUntil}", botUserId, current.Id, current.PaidUntil);
            return current;
        }

        /// <summary> Закрыть истёкшие подписки. Возвращает закрытые — чтобы уведомить юзеров </summary>
        public async Task<List<SubscriptionModel>> ExpireOutdatedAsync(CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;

            var list = await subs.GetDbSet()
                .Where(x => (x.Status == ESubscriptionStatus.Active || x.Status == ESubscriptionStatus.Canceled) && x.PaidUntil <= now)
                .ToListAsync(ct);

            foreach (var s in list)
            {
                s.Status = ESubscriptionStatus.Expired;
                await subs.UpdateAsync(s);
            }

            return list;
        }
    }
}
