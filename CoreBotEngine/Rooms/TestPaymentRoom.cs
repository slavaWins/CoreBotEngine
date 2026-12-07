using CoreBotEngine.Commons;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Engine;
using CoreBotEngine.Payments;

namespace CoreBotEngine.Rooms
{
    /// <summary> Эмуляция платёжной системы. Контекст: PaymentRoomData </summary>
    public class TestPaymentRoom(PaymentService payments, TariffCatalog tariffs) : BaseRoom
    {
        public override async Task<BotResponse> HandleAsync()
        {
            var data = GetData<PaymentRoomData>();
            var payment = await payments.GetAsync(data.PaymentId, Ct);

            if (payment == null || payment.BotUserId != User.Id || payment.Status != EPaymentStatus.Pending)
            {
                return await GoHome("Платёж не найден или уже обработан.");
            }

            var title = tariffs.Title(payment.TariffKey);

            SetText("🧪 Тестовая платёжная система\n\n"
                + $"Тариф: {title}\n"
                + $"Сумма: {MoneyFormat.Format(payment.Amount, payment.Currency)}\n"
                + $"Срок: {payment.Days} дн.\n"
                + $"Платёж №{payment.Id}\n\n"
                + "Это эмуляция оплаты, деньги не списываются.");

            if (AddButton("✅ Оплатить", "pay").Is)
            {
                var sub = await payments.ConfirmAsync(payment.Id, null, notifyUser: false, Ct);
                await ReloadSubscriptionAsync();

                var until = sub != null ? FormatDate(sub.PaidUntil) : "";
                return await GoHome($"✅ Оплата прошла!\nТариф «{title}» активен до {until}");
            }

            if (AddButton("💥 Ошибка оплаты", "fail").Is)
            {
                await payments.FailPaymentAsync(payment.Id, Ct);
                return await SetRoom<TariffsRoom>(notice: "❌ Оплата не прошла (тест)");
            }

            AddLine();
            if (AddButton("⬅️ Отмена", "cancel").Is)
            {
                await payments.CancelPaymentAsync(payment.Id, Ct);
                return await SetRoom<TariffsRoom>();
            }

            return Response;
        }
    }
}
