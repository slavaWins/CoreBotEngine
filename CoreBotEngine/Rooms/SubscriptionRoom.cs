using CoreBotEngine.Data.Models;
using CoreBotEngine.Engine;
using CoreBotEngine.Payments;
using CoreBotEngine.Payments.VkDonut;

namespace CoreBotEngine.Rooms
{
    public enum SubscriptionSteps
    {
        info,
        cancelConfirm,
    }

    /// <summary> Меню "💳 Подписка": инфо о подписке и отмена с подтверждением </summary>
    public class SubscriptionRoom(SubscriptionService subscriptions, PaymentService payments) : BaseRoomEnum<SubscriptionSteps>
    {
        public override async Task<BotResponse> HandleAsync()
        {
            if (StepIs(SubscriptionSteps.cancelConfirm)) return await CancelConfirm();

            var sub = Subscription;

            if (sub == null)
            {
                SetText("💳 Подписка\n\nСейчас у вас бесплатный тариф.\nОформите подписку, чтобы открыть все возможности бота.");

                if (AddButton("💎 Оформить подписку", "buy").Is) return await SetRoom<TariffsRoom>();
            }
            else
            {
                var status = sub.Status == ESubscriptionStatus.Active
                    ? "✅ активна"
                    : $"🚫 отменена — доступ сохранится до {FormatDate(sub.PaidUntil)}";

                var provider = payments.GetProvider(sub.ProviderKey)?.Title ?? sub.ProviderKey;

                SetText("💳 Подписка\n\n"
                    + $"Тариф: {TariffTitle}\n"
                    + $"Статус: {status}\n"
                    // VK Донат продлевается сам
                    + (sub.AutoRenew && sub.ProviderKey == VkDonutRegularProvider.ProviderKey
                        ? $"Продлится автоматически: {FormatDate(sub.PaidUntil)}\n"
                        : $"Оплачено до: {FormatDate(sub.PaidUntil)}\n")
                    + $"Автопродление: {(sub.AutoRenew ? "включено" : "выключено")}\n"
                    + $"Способ оплаты: {provider}");

                if (sub.Status == ESubscriptionStatus.Active)
                {
                    if (AddButton("🚫 Отменить подписку", "cancel").Is) return await SetStep(SubscriptionSteps.cancelConfirm);
                }

                if (AddButton(sub.Status == ESubscriptionStatus.Active ? "⏫ Продлить / сменить тариф" : "💎 Возобновить", "buy").Is)
                {
                    return await SetRoom<TariffsRoom>();
                }
            }

            AddLine();
            if (AddButton("🏠 На главную", "back").Is) return await GoHome();

            return Response;
        }

        private async Task<BotResponse> CancelConfirm()
        {
            var sub = Subscription;
            if (sub is not { Status: ESubscriptionStatus.Active }) return await SetStep(SubscriptionSteps.info);

            // автопродление отключается только у провайдера (VK Донат)
            var manual = sub.AutoRenew ? payments.GetProvider(sub.ProviderKey)?.ManualCancelText : null;
            if (manual != null)
            {
                SetText("🚫 Отмена подписки\n\n" + manual);
                if (AddButton("⬅️ Назад", "no").Is) return await SetStep(SubscriptionSteps.info);
                return Response;
            }

            SetText($"Вы уверены, что хотите отменить подписку «{TariffTitle}»?\n\n"
                + $"Доступ сохранится до {FormatDate(sub.PaidUntil)}, после этого подписка не продлится и деньги больше не спишутся.");

            if (AddButton("✅ Да, отменить", "yes").Is)
            {
                var canceled = await subscriptions.CancelAsync(User.Id, Ct);
                await ReloadSubscriptionAsync();

                var until = canceled != null ? FormatDate(canceled.PaidUntil) : "";
                return await SetStep(SubscriptionSteps.info, $"Подписка отменена. Всё доступно до {until}.");
            }

            if (AddButton("↩️ Нет, оставить", "no").Is) return await SetStep(SubscriptionSteps.info);

            return Response;
        }
    }
}
