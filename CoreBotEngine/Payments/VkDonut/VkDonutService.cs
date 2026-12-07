using CoreBotEngine.Commons;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;
using CoreBotEngine.Rooms;

namespace CoreBotEngine.Payments.VkDonut
{
    /// <summary> Событие сообщества из VkLongPollService -> свой DI scope -> VkDonutService -> журнал </summary>
    public class VkDonutDispatcher(IServiceScopeFactory scopeFactory, VkDonutSettings settings, VkDonutJournal journal)
    {
        public bool IsEnabled => settings.Enabled;

        public async Task DispatchAsync(string json, CancellationToken ct)
        {
            var ev = VkDonutEvent.Parse(json);
            if (ev == null) return;

            // сырое событие о деньгах — всегда в лог: по нему можно восстановить оплату руками
            if (ev.Type.StartsWith(VkDonutEventTypes.Prefix, StringComparison.Ordinal) || settings.IsOneTimeEvent(ev.Type))
            {
                Log.Information("[VkDonut] event {Raw}", ev.Raw);
            }

            string result;
            try
            {
                using var scope = scopeFactory.CreateScope();
                result = await scope.ServiceProvider.GetRequiredService<VkDonutService>().HandleAsync(ev, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Error(ex, "[VkDonut] event {Type} of user {UserId} failed", ev.Type, ev.UserId);
                result = "❌ ошибка: " + ex.Message;
            }

            if (ev.Type.StartsWith(VkDonutEventTypes.Prefix, StringComparison.Ordinal)) Log.Information("[VkDonut] {Type} → {Result}", ev.Type, result);
            journal.Add(ev, result);
        }
    }

    /// <summary>
    /// Донаты -> подписки бота. Регулярная поддержка на любую сумму — максимальный тариф (VkDonutRegularProvider.TopTariff),
    /// разовый донат — самый дорогой тариф, на который хватает суммы.
    /// </summary>
    public class VkDonutService(
        VkDonutSettings settings,
        TariffCatalog tariffs,
        PaymentService payments,
        SubscriptionService subscriptions,
        BotUserRepository users,
        MessengerHub hub,
        BotEngineOptions options,
        BotNotifier notifier)
    {
        /// <summary> Обработать событие. Вернёт короткий итог для журнала </summary>
        public async Task<string> HandleAsync(VkDonutEvent ev, CancellationToken ct = default)
        {
            if (settings.IsOneTimeActive && settings.IsOneTimeEvent(ev.Type))
            {
                return await PaidAsync(ev, VkDonutOneTimeProvider.ProviderKey, ct);
            }

            if (!settings.IsRegularActive) return "не обработано";

            switch (ev.Type)
            {
                case VkDonutEventTypes.Create:
                case VkDonutEventTypes.Prolonged:
                    return await PaidAsync(ev, VkDonutRegularProvider.ProviderKey, ct);

                case VkDonutEventTypes.Cancelled:
                case VkDonutEventTypes.Expired:
                    return await CanceledAsync(ev, ct);

                case VkDonutEventTypes.PriceChanged:
                    return await PriceChangedAsync(ev, ct);

                default:
                    return "не обработано";
            }
        }

        /// <summary> Пришли деньги: оформление, продление или разовый донат </summary>
        private async Task<string> PaidAsync(VkDonutEvent ev, string providerKey, CancellationToken ct)
        {
            var user = await GetUserAsync(ev, ct);
            if (user == null) return "нет user_id";

            var pending = await payments.FindPendingAsync(user.Id, providerKey, ct);
            var tariff = providerKey == VkDonutRegularProvider.ProviderKey
                ? VkDonutRegularProvider.TopTariff(tariffs.All)
                : PickTariff(SupportedTariffs(providerKey), ev.Amount, pending?.TariffKey);

            if (tariff == null)
            {
                Log.Warning("[VkDonut] user #{UserId}: no tariff for {Amount} RUB ({Provider})", user.Id, ev.Amount, providerKey);

                var min = SupportedTariffs(providerKey).OrderBy(x => x.Price).FirstOrDefault();
                await notifier.SendTextAsync(user.Id,
                    $"💛 Спасибо за донат {MoneyFormat.Format(ev.Amount, "RUB")}!"
                    + (min != null ? $"\nПодписка в боте включается от {min.PriceText}, поэтому сейчас она не активирована." : ""), ct);

                return "нет подходящего тарифа";
            }

            var accepted = await payments.AcceptExternalAsync(user.Id, tariff, ev.Amount, providerKey, ev.EventId, pending, ct: ct);
            return accepted ? $"✅ тариф «{tariff.Title}» выдан юзеру #{user.Id}" : "повтор, уже засчитано";
        }

        /// <summary> Отменил или ВК не смог списать: оплаченный срок не трогаем, дальше не продлеваем </summary>
        private async Task<string> CanceledAsync(VkDonutEvent ev, CancellationToken ct)
        {
            var user = ev.UserId > 0 ? await users.FindCachedAsync(EMessenger.Vk, ev.UserId.ToString(), ct) : null;
            if (user == null) return "юзера нет в боте";

            var sub = await subscriptions.CanceledAtProviderAsync(user.Id, VkDonutRegularProvider.ProviderKey, ct);
            if (sub == null) return "активной подписки VK Донат нет";

            await notifier.SendTextAsync(user.Id,
                $"Подписка VK Донат отменена. Тариф «{tariffs.Title(sub.TariffKey)}» доступен до {BotTime.FormatDate(sub.PaidUntil)}.", ct);

            return $"подписка #{sub.Id} отменена";
        }

        /// <summary>
        /// Сменил сумму поддержки или вернул её после отмены (ВК присылает то же событие) — значит, подписка есть, если amount_new > 0.
        /// Отменена или нет — включаем. Уже активна — срок не трогаем: это не новое списание.
        /// </summary>
        private async Task<string> PriceChangedAsync(VkDonutEvent ev, CancellationToken ct)
        {
            if (ev.AmountNew <= 0) return "amount_new = 0 — не подписка";

            var user = await GetUserAsync(ev, ct);
            if (user == null) return "нет user_id";

            // доплата за более дорогой уровень — в статистику
            if (ev.AmountDiff > 0 && VkDonutRegularProvider.TopTariff(tariffs.All) is { } top
                && await payments.FindByProviderIdAsync(VkDonutRegularProvider.ProviderKey, ev.EventId, ct) == null)
            {
                await payments.AddPaidAsync(user.Id, top, ev.AmountDiff, VkDonutRegularProvider.ProviderKey, ev.EventId, ct);
            }

            var tariff = VkDonutRegularProvider.TopTariff(tariffs.All);
            if (tariff == null) return "в боте нет месячного тарифа";

            var current = await subscriptions.GetActiveFreshAsync(user.Id, ct);
            if (current is { Status: ESubscriptionStatus.Active, AutoRenew: true, ProviderKey: VkDonutRegularProvider.ProviderKey }
                && string.Equals(current.TariffKey, tariff.Key, StringComparison.OrdinalIgnoreCase))
            {
                return $"сумма теперь {MoneyFormat.Format(ev.AmountNew, "RUB")}, подписка уже активна";
            }

            var sub = await subscriptions.ActivateFromProviderAsync(user.Id, tariff, VkDonutRegularProvider.ProviderKey, ct);

            // начал оплату в боте, а в ВК вернул старую подписку — нового платежа не будет, ждать его не нужно
            var pending = await payments.FindPendingAsync(user.Id, VkDonutRegularProvider.ProviderKey, ct);
            if (pending != null) await payments.CancelPaymentAsync(pending.Id, ct);

            // юзер в тарифах / на экране оплаты — уводим на главную, чтобы сменилась клавиатура
            var text = $"✅ Подписка VK Донат активна!\nТариф «{tariff.Title}», продлится автоматически {BotTime.FormatDate(sub.PaidUntil)}";
            var pushed = await notifier.PushRoomAsync(user.Id, null, 0, text, u => u.Room == nameof(TariffsRoom), ct);
            if (!pushed) await notifier.SendTextAsync(user.Id, text, ct);

            return $"✅ тариф «{tariff.Title}» включён юзеру #{user.Id} до {BotTime.FormatDate(sub.PaidUntil)}";
        }

        /// <summary> Задонатил, ни разу не написав боту, — регистрируем, чтобы подписка ждала его при первом входе </summary>
        private async Task<BotUserModel?> GetUserAsync(VkDonutEvent ev, CancellationToken ct)
        {
            if (ev.UserId <= 0) return null;

            var id = ev.UserId.ToString();
            var msg = new BotIncomingMessage { Messenger = EMessenger.Vk, ChatId = id, UserId = id };

            return (await users.FindOrCreateAsync(msg, hub.Get(EMessenger.Vk), options.HomeRoom!.Name, ct)).User;
        }

        private List<TariffConfig> SupportedTariffs(string providerKey)
        {
            var provider = payments.GetProvider(providerKey);
            return tariffs.All.Where(t => provider == null || provider.IsSupportedTariff(t)).ToList();
        }

        /// <summary> Самый дорогой тариф, на который хватает суммы. При равной цене — тот, который юзер выбрал в боте </summary>
        public static TariffConfig? PickTariff(IEnumerable<TariffConfig> list, decimal amount, string? preferredKey = null)
            => list.Where(t => t.Price > 0 && t.Price <= amount)
                .OrderByDescending(t => t.Price)
                .ThenByDescending(t => string.Equals(t.Key, preferredKey, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();

        public static bool IsRub(TariffConfig tariff) => string.Equals(tariff.Currency, "RUB", StringComparison.OrdinalIgnoreCase);
    }
}
