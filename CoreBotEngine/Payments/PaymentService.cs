using CoreBotEngine.Commons;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;
using CoreBotEngine.Rooms;

namespace CoreBotEngine.Payments
{
    public class PaymentService(
        PaymentRepository payments,
        SubscriptionService subscriptions,
        IEnumerable<IPaymentProvider> providers,
        TariffCatalog tariffs,
        BotNotifier notifier)
    {
        /// <summary> Подтверждение платежа — строго по одному (кнопка "Проверить" и воркер могут прийти одновременно) </summary>
        private static readonly SemaphoreSlim ConfirmLock = new(1, 1);

        /// <summary> Доступные способы оплаты для мессенджера юзера (и тарифа, если указан) </summary>
        public IEnumerable<IPaymentProvider> ProvidersFor(EMessenger messenger, TariffConfig? tariff = null)
            => providers.Where(p => p.IsEnabled && p.IsSupported(messenger) && (tariff == null || p.IsSupportedTariff(tariff)));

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

            PaymentStartResult result;
            try
            {
                result = await provider.CreatePaymentAsync(payment, user, tariff, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Error(ex, "[Payments] #{Id} create failed at {Provider}", payment.Id, provider.Key);

                payment.Status = EPaymentStatus.Failed;
                await payments.UpdateAsync(payment);

                return new PaymentStartResult
                {
                    PaymentId = payment.Id,
                    Error = "😔 Не получилось создать платёж. Попробуйте чуть позже"
                        + (ProvidersFor(user.Messenger, tariff).Count() > 1 ? " или выберите другой способ оплаты." : "."),
                };
            }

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
            await ConfirmLock.WaitAsync(ct);
            try
            {
                return await ConfirmCoreAsync(paymentId, providerPaymentId, notifyUser, ct);
            }
            finally
            {
                ConfirmLock.Release();
            }
        }

        private async Task<SubscriptionModel?> ConfirmCoreAsync(long paymentId, string? providerPaymentId, bool notifyUser, CancellationToken ct)
        {
            var payment = await GetAsync(paymentId, ct);
            if (payment == null) return null;

            // Статус из БД мимо трекинга EF: платёж мог подтвердить другой scope (воркер / второе нажатие)
            var actualStatus = await payments.GetDbSet().AsNoTracking()
                .Where(x => x.Id == paymentId).Select(x => x.Status).FirstAsync(ct);

            if (actualStatus == EPaymentStatus.Succeeded)
            {
                payment.Status = EPaymentStatus.Succeeded;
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
                var text = $"✅ Оплата получена!\nТариф «{tariffs.Title(payment.TariffKey)}» активен до {BotTime.FormatDate(sub.PaidUntil)}";

                // Юзер ещё на экране оплаты — уводим на главную, чтобы сменилась клавиатура ("Проверить"/"Отменить" больше не нужны)
                var pushed = await notifier.PushRoomAsync(payment.BotUserId, null, 0, text, u => IsWaitingForPayment(u, payment.Id), ct);
                if (!pushed) await notifier.SendTextAsync(payment.BotUserId, text, ct);
            }

            return sub;
        }

        /// <summary> Кнопка "Проверить оплату": спросить провайдера и, если оплачено, выдать подписку </summary>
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

        /// <summary>
        /// Юзер отменил оплату. У провайдеров с опросом платёж отменяется и у них (старая ссылка перестаёт работать),
        /// после этого платёж больше не проверяется.
        /// Вернёт Succeeded, если юзер успел оплатить — тогда подписка уже выдана.
        /// </summary>
        public async Task<EPaymentStatus> CancelPaymentAsync(long paymentId, CancellationToken ct = default)
        {
            var payment = await GetAsync(paymentId, ct);
            if (payment == null) return EPaymentStatus.Failed;
            if (payment.Status != EPaymentStatus.Pending) return payment.Status;

            if (GetProvider(payment.ProviderKey) is IPollingPaymentProvider polling)
            {
                EPaymentStatus atProvider;
                try
                {
                    atProvider = await polling.CancelAtProviderAsync(payment, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning("[Payments] #{Id} cancel at {Provider} failed: {Err}", payment.Id, payment.ProviderKey, ex.Message);
                    atProvider = EPaymentStatus.Pending;
                }

                if (atProvider == EPaymentStatus.Succeeded)
                {
                    await ConfirmAsync(payment.Id, null, notifyUser: false, ct);
                    return EPaymentStatus.Succeeded;
                }

                if (atProvider == EPaymentStatus.Pending)
                {
                    // Банк не ответил — оставляем Pending: воркер досмотрит платёж до конца жизни ссылки,
                    // чтобы не потерять деньги, если юзер всё-таки оплатит
                    Log.Warning("[Payments] #{Id} not canceled at {Provider}, keep polling until link expires", payment.Id, payment.ProviderKey);
                    return EPaymentStatus.Canceled;
                }
            }

            await SetFinalStatusAsync(paymentId, EPaymentStatus.Canceled, ct);
            Log.Information("[Payments] #{Id} canceled by user", payment.Id);
            return EPaymentStatus.Canceled;
        }

        #region Оплата пришла событием (VK Донат)

        /// <summary> Последний неоплаченный платёж юзера у провайдера </summary>
        public Task<PaymentModel?> FindPendingAsync(long botUserId, string providerKey, CancellationToken ct = default)
            => payments.GetDbSet()
                .Where(x => x.BotUserId == botUserId && x.ProviderKey == providerKey && x.Status == EPaymentStatus.Pending)
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync(ct);

        /// <summary>
        /// Провайдер сообщил об оплате сам, без нашего id платежа: закрываем pending (юзер начал оплату в боте)
        /// или заводим новый платёж (продление, оплата мимо бота) и выдаём подписку.
        /// false — оплата с таким providerPaymentId уже засчитана.
        /// </summary>
        public async Task<bool> AcceptExternalAsync(long botUserId, TariffConfig tariff, decimal amount, string providerKey,
            string providerPaymentId, PaymentModel? pending = null, bool notifyUser = true, CancellationToken ct = default)
        {
            var same = await FindByProviderIdAsync(providerKey, providerPaymentId, ct);
            if (same is { Status: EPaymentStatus.Succeeded }) return false;

            var payment = same ?? pending ?? new PaymentModel { BotUserId = botUserId, ProviderKey = providerKey, Status = EPaymentStatus.Pending };

            // юзер мог заплатить не за тот тариф, который выбрал в боте
            payment.TariffKey = tariff.Key;
            payment.Amount = amount;
            payment.Currency = tariff.Currency;
            payment.Days = tariff.Days;
            payment.ProviderPaymentId = providerPaymentId;

            if (payment.Id == 0) await payments.CreateAsync(payment);
            else await payments.UpdateAsync(payment);

            await ConfirmAsync(payment.Id, providerPaymentId, notifyUser, ct);
            return true;
        }

        /// <summary> Записать уже прошедшую доплату, которая не меняет срок подписки (для статистики) </summary>
        public Task AddPaidAsync(long botUserId, TariffConfig tariff, decimal amount, string providerKey, string providerPaymentId, CancellationToken ct = default)
            => payments.CreateAsync(new PaymentModel
            {
                BotUserId = botUserId,
                TariffKey = tariff.Key,
                Amount = amount,
                Currency = tariff.Currency,
                Days = 0,
                ProviderKey = providerKey,
                ProviderPaymentId = providerPaymentId,
                Status = EPaymentStatus.Succeeded,
                PaidAt = DateTime.UtcNow,
            });

        #endregion

        /// <summary> Юзер сейчас на экране ожидания именно этого платежа </summary>
        private static bool IsWaitingForPayment(BotUserModel user, long paymentId)
        {
            if (user.Room == nameof(TariffsRoom) && user.RoomStep == (int)TariffsSteps.waiting)
                return RoomData.Deserialize<TariffsRoomData>(user.RoomDataJson)?.PaymentId == paymentId;

            if (user.Room == nameof(TestPaymentRoom))
                return RoomData.Deserialize<PaymentRoomData>(user.RoomDataJson)?.PaymentId == paymentId;

            return false;
        }

        #region Опрос статуса (PaymentPollingWorker)

        /// <summary> Сколько ещё ждать финального статуса от банка после истечения ссылки, прежде чем закрыть платёж самим </summary>
        private static readonly TimeSpan ExpireGrace = TimeSpan.FromMinutes(10);

        /// <summary>
        /// Платежи для опроса: только Pending, созданные не раньше чем "жизнь ссылки + запас".
        /// Отменённые юзером, оплаченные и истёкшие не проверяются — банк лишний раз не дёргаем.
        /// </summary>
        public async Task<List<PaymentModel>> GetPaymentsToPollAsync(IPollingPaymentProvider provider, int limit, CancellationToken ct = default)
        {
            var from = DateTime.UtcNow - provider.PaymentLifetime - ExpireGrace - TimeSpan.FromMinutes(5);

            return await payments.GetDbSet().AsNoTracking()
                .Where(x => x.ProviderKey == provider.Key && x.ProviderPaymentId != null)
                .Where(x => x.Status == EPaymentStatus.Pending && x.CreatedAt >= from)
                .OrderByDescending(x => x.Id)
                .Take(limit)
                .ToListAsync(ct);
        }

        /// <summary> Спросить провайдера про один платёж. Оплачено — выдать подписку и написать юзеру </summary>
        public async Task<EPaymentStatus> PollAsync(PaymentModel snapshot, IPollingPaymentProvider provider, CancellationToken ct = default)
        {
            var status = await provider.CheckPaymentAsync(snapshot, ct);

            if (status == EPaymentStatus.Succeeded)
            {
                await ConfirmAsync(snapshot.Id, null, notifyUser: true, ct);
                return status;
            }

            var expired = snapshot.CreatedAt < DateTime.UtcNow - provider.PaymentLifetime;

            if (status is EPaymentStatus.Canceled or EPaymentStatus.Failed)
            {
                await SetFinalStatusAsync(snapshot.Id, status, ct);
                Log.Information("[Payments] #{Id} {Status} at {Provider}", snapshot.Id, status, provider.Key);
            }
            else if (snapshot.CreatedAt < DateTime.UtcNow - provider.PaymentLifetime - ExpireGrace)
            {
                // ссылка истекла, а банк так и не дал финальный статус — закрываем сами
                status = EPaymentStatus.Canceled;
                expired = true;
                await SetFinalStatusAsync(snapshot.Id, status, ct);
                Log.Information("[Payments] #{Id} expired (no final status from {Provider})", snapshot.Id, provider.Key);
            }
            else
            {
                return status; // ещё ждём
            }

            // Юзер всё ещё на экране оплаты — возвращаем к тарифам с новой клавиатурой
            var notice = expired || status == EPaymentStatus.Canceled
                ? "⌛ Время на оплату вышло. Можно оформить заново."
                : "❌ Оплата не прошла. Попробуйте ещё раз.";

            await notifier.PushRoomAsync(snapshot.BotUserId, nameof(TariffsRoom), (int)TariffsSteps.list, notice,
                u => IsWaitingForPayment(u, snapshot.Id), ct);

            return status;
        }

        #endregion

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
