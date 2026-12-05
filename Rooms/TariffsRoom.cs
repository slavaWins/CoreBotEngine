using CoreBotEngine.Data.Models;
using CoreBotEngine.Engine;
using CoreBotEngine.Payments;
using System.Text;

namespace CoreBotEngine.Rooms
{
    public enum TariffsSteps
    {
        list,
        providers,
        waiting,
    }

    public class TariffsRoomData
    {
        public string? TariffKey { get; set; }
        public long PaymentId { get; set; }
        public string? PaymentUrl { get; set; }
    }

    /// <summary> Выбор тарифа -> выбор платёжки -> оплата </summary>
    public class TariffsRoom(TariffCatalog tariffs, PaymentService payments) : BaseRoomEnum<TariffsSteps>
    {
        public override async Task<BotResponse> HandleAsync()
        {
            if (StepIs(TariffsSteps.providers)) return await Providers();
            if (StepIs(TariffsSteps.waiting)) return await Waiting();

            await TrackAsync(BotEvents.TariffsOpened);

            var sb = new StringBuilder("💎 Тарифы\n\n");
            sb.Append("Сейчас: ").Append(TariffTitle);
            if (Subscription != null) sb.Append(" (до ").Append(FormatDate(Subscription.PaidUntil)).Append(')');

            if (tariffs.All.Count == 0) sb.Append("\n\nПлатные тарифы пока не настроены.");

            foreach (var t in tariffs.All)
            {
                sb.Append("\n\n").Append(t.Title).Append(" — ").Append(t.PriceText).Append(" / ").Append(t.Days).Append(" дн.");
                if (!string.IsNullOrWhiteSpace(t.Description)) sb.Append('\n').Append(t.Description);

                if (AddButton($"{t.Title} — {t.PriceText}", "tariff:" + t.Key).Is)
                {
                    SetData(new TariffsRoomData { TariffKey = t.Key });
                    return await SetStep(TariffsSteps.providers);
                }
            }

            SetText(sb.ToString());

            AddLine();
            if (AddButton("🏠 На главную", "back").Is) return await GoHome();

            return Response;
        }

        private async Task<BotResponse> Providers()
        {
            var data = GetData<TariffsRoomData>();
            var tariff = tariffs.Get(data.TariffKey);
            if (tariff == null) return await SetStep(TariffsSteps.list);

            SetText($"Тариф: {tariff.Title}\nСумма: {tariff.PriceText}\nСрок: {tariff.Days} дн.\n\nВыберите способ оплаты:");

            var list = payments.ProvidersFor(Messenger).ToList();
            if (list.Count == 0) AddText("\n😔 Сейчас нет доступных способов оплаты.");

            foreach (var provider in list)
            {
                if (AddButton(provider.Title, "pay:" + provider.Key).Is)
                {
                    var start = await payments.StartAsync(User, tariff, provider, Ct);

                    if (!string.IsNullOrEmpty(start.RedirectRoom))
                    {
                        return await SetRoom(start.RedirectRoom, 0, new PaymentRoomData { PaymentId = start.PaymentId });
                    }

                    data.PaymentId = start.PaymentId;
                    data.PaymentUrl = start.Url;
                    SetData(data);
                    return await SetStep(TariffsSteps.waiting);
                }
            }

            AddLine();
            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(TariffsSteps.list);

            return Response;
        }

        private async Task<BotResponse> Waiting()
        {
            var data = GetData<TariffsRoomData>();
            if (data.PaymentId == 0) return await SetStep(TariffsSteps.list);

            SetText($"💳 Оплата\n\nПерейдите по ссылке для оплаты:\n{data.PaymentUrl}\n\nПосле оплаты нажмите «Проверить оплату».");

            if (AddButton("🔄 Проверить оплату", "check").Is)
            {
                var status = await payments.CheckAsync(data.PaymentId, Ct);

                if (status == EPaymentStatus.Succeeded)
                {
                    await ReloadSubscriptionAsync();
                    var until = Subscription != null ? FormatDate(Subscription.PaidUntil) : "";
                    return await GoHome($"✅ Оплата прошла! Тариф «{TariffTitle}» активен до {until}");
                }

                if (status is EPaymentStatus.Canceled or EPaymentStatus.Failed)
                {
                    return await SetStep(TariffsSteps.list, "❌ Оплата не прошла");
                }

                return await Refresh("⏳ Оплата пока не поступила");
            }

            if (AddButton("❌ Отменить", "cancel").Is)
            {
                await payments.CancelPaymentAsync(data.PaymentId, Ct);
                return await SetStep(TariffsSteps.list);
            }

            return Response;
        }
    }
}
