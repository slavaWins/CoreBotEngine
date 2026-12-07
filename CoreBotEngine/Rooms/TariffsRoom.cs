using CoreBotEngine.Commons;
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

        /// <summary> Подсказка провайдера: что нажать по ссылке </summary>
        public string? Hint { get; set; }

        /// <summary> До какого времени (UTC) действует ссылка. null — без ограничения </summary>
        public DateTime? ExpiresAt { get; set; }
    }

    /// <summary> Выбор тарифа -> выбор платёжки (если она одна — шаг пропускается) -> оплата </summary>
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
                    var data = new TariffsRoomData { TariffKey = t.Key };
                    SetData(data);

                    // Способ оплаты один — выбирать нечего, сразу к оплате. Ошибка — остаёмся на списке тарифов
                    var available = payments.ProvidersFor(Messenger, t).ToList();
                    if (available.Count == 1) return await StartPayment(data, t, available[0]);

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

            var list = payments.ProvidersFor(Messenger, tariff).ToList();
            if (list.Count == 0) AddText("\n😔 Сейчас нет доступных способов оплаты.");

            foreach (var provider in list)
            {
                if (AddButton(provider.Title, "pay:" + provider.Key).Is)
                {
                    return await StartPayment(data, tariff, provider);
                }
            }

            AddLine();
            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(TariffsSteps.list);

            return Response;
        }

        /// <summary> Создать платёж и открыть экран оплаты. Не получилось — перерисовать текущий шаг с ошибкой </summary>
        private async Task<BotResponse> StartPayment(TariffsRoomData data, TariffConfig tariff, IPaymentProvider provider)
        {
            var start = await payments.StartAsync(User, tariff, provider, Ct);
            if (!start.IsSuccess) return await Refresh(start.Error);

            if (!string.IsNullOrEmpty(start.RedirectRoom))
            {
                return await SetRoom(start.RedirectRoom, 0, new PaymentRoomData { PaymentId = start.PaymentId });
            }

            data.PaymentId = start.PaymentId;
            data.PaymentUrl = start.Url;
            data.Hint = start.Hint;
            data.ExpiresAt = provider is IPollingPaymentProvider polling ? DateTime.UtcNow + polling.PaymentLifetime : null;
            SetData(data);
            return await SetStep(TariffsSteps.waiting);
        }

        private async Task<BotResponse> Waiting()
        {
            var data = GetData<TariffsRoomData>();
            if (data.PaymentId == 0) return await SetStep(TariffsSteps.list);

            var expires = data.ExpiresAt != null
                ? $"\n\n⏳ Ссылка действует до {BotTime.ToLocal(data.ExpiresAt.Value):HH:mm}"
                : "";

            var hint = string.IsNullOrWhiteSpace(data.Hint) ? "" : "\n\n👉 " + data.Hint;

            SetText($"💳 Оплата\n\nПерейдите по ссылке для оплаты:\n{data.PaymentUrl}{hint}{expires}\n\n"
                + "Бот сам увидит оплату и напишет сюда в течение минуты. Можно и не ждать — нажмите «Проверить оплату».");

            if (AddButton("🔄 Проверить оплату", "check").Is)
            {
                var status = await payments.CheckAsync(data.PaymentId, Ct);

                if (status == EPaymentStatus.Succeeded)
                {
                    await ReloadSubscriptionAsync();
                    var until = Subscription != null ? FormatDate(Subscription.PaidUntil) : "";
                    return await GoHome($"✅ Оплата прошла! Тариф «{TariffTitle}» активен до {until}");
                }

                if (status == EPaymentStatus.Canceled && data.ExpiresAt != null && data.ExpiresAt < DateTime.UtcNow)
                {
                    return await SetStep(TariffsSteps.list, "⌛ Время на оплату вышло. Можно оформить заново.");
                }

                if (status is EPaymentStatus.Canceled or EPaymentStatus.Failed)
                {
                    return await SetStep(TariffsSteps.list, "❌ Оплата не прошла");
                }

                return await Refresh("⏳ Оплата пока не поступила");
            }

            if (AddButton("❌ Отменить", "cancel").Is)
            {
                var status = await payments.CancelPaymentAsync(data.PaymentId, Ct);

                // Успел оплатить до нажатия "Отменить" — деньги не возвращаем, подписка уже выдана
                if (status == EPaymentStatus.Succeeded)
                {
                    await ReloadSubscriptionAsync();
                    var until = Subscription != null ? FormatDate(Subscription.PaidUntil) : "";
                    return await GoHome($"✅ Оплата уже прошла! Тариф «{TariffTitle}» активен до {until}");
                }

                return await SetStep(TariffsSteps.list, "Оплата отменена.");
            }

            return Response;
        }
    }
}
