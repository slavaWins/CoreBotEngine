using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Payments.Tinkoff
{
    /// <summary>
    /// Оплата картой / СБП через интернет-эквайринг Т-Банка.
    /// Юзер получает ссылку на платёжную форму банка. Вебхуков нет (бот закрыт снаружи) —
    /// статус проверяет PaymentPollingWorker каждые CheckIntervalSeconds и кнопка "Проверить оплату".
    /// Включается Bot:Payments:Tinkoff:Enabled = true.
    /// </summary>
    public class TinkoffPaymentProvider(TinkoffSettings settings, TinkoffClient client) : IPollingPaymentProvider
    {
        public const string ProviderKey = "tinkoff";

        private static readonly HashSet<string> CanceledStatuses = new() { "CANCELED", "DEADLINE_EXPIRED", "REVERSED" };
        private static readonly HashSet<string> FailedStatuses = new() { "REJECTED", "AUTH_FAIL", "ATTEMPTS_EXPIRED", "REFUNDED", "PARTIAL_REFUNDED" };

        public string Key => ProviderKey;

        public string Title => settings.IsDemo ? settings.Title + " (демо)" : settings.Title;

        public bool IsEnabled => settings.IsConfigured;

        public bool SupportsRecurring => false;

        public bool IsSupported(EMessenger messenger) => true;

        public TimeSpan PollInterval => TimeSpan.FromSeconds(Math.Max(5, settings.CheckIntervalSeconds));

        public TimeSpan PaymentLifetime => TimeSpan.FromMinutes(Math.Max(5, settings.PaymentLifetimeMinutes));

        public async Task<PaymentStartResult> CreatePaymentAsync(PaymentModel payment, BotUserModel user, TariffConfig tariff, CancellationToken ct = default)
        {
            if (!string.Equals(payment.Currency, "RUB", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"Т-Банк принимает только RUB, а у тарифа {tariff.Key} — {payment.Currency}");
            }

            var kopecks = (long)Math.Round(payment.Amount * 100m, MidpointRounding.AwayFromZero);
            var orderId = $"{settings.OrderPrefix}{payment.Id}-{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}";
            var description = Cut($"Подписка «{tariff.Title}» на {payment.Days} дн.", 140);

            var p = new Dictionary<string, object?>
            {
                ["Amount"] = kopecks,
                ["OrderId"] = orderId,
                ["Description"] = description,
                ["Language"] = "ru",
                ["RedirectDueDate"] = DateTimeOffset.UtcNow.Add(PaymentLifetime).ToString("yyyy-MM-dd'T'HH:mm:sszzz"),
                ["DATA"] = new Dictionary<string, string>
                {
                    ["BotUserId"] = user.Id.ToString(),
                    ["Messenger"] = user.Messenger.ToString(),
                    ["BotPaymentId"] = payment.Id.ToString(),
                },
            };

            // Пусто — банк возьмёт страницы из настроек терминала в ЛК
            var successUrl = FirstNotEmpty(settings.SuccessUrl, settings.ReturnUrl);
            var failUrl = FirstNotEmpty(settings.FailUrl, settings.ReturnUrl);
            if (successUrl != null) p["SuccessURL"] = successUrl;
            if (failUrl != null) p["FailURL"] = failUrl;

            if (settings.Receipt.Enabled)
            {
                p["Receipt"] = new Dictionary<string, object?>
                {
                    ["Email"] = settings.Receipt.Email,
                    ["Taxation"] = settings.Receipt.Taxation,
                    ["Items"] = new[]
                    {
                        new Dictionary<string, object?>
                        {
                            ["Name"] = Cut(description, 128),
                            ["Price"] = kopecks,
                            ["Quantity"] = 1,
                            ["Amount"] = kopecks,
                            ["Tax"] = settings.Receipt.Tax,
                            ["PaymentMethod"] = "full_payment",
                            ["PaymentObject"] = "service",
                        },
                    },
                };
            }

            var r = await client.InitAsync(p, ct);

            if (!r.Success || string.IsNullOrEmpty(r.PaymentUrl))
            {
                throw new InvalidOperationException("Т-Банк Init: " + r.Error);
            }

            return new PaymentStartResult
            {
                Url = r.PaymentUrl,
                ProviderPaymentId = r.PaymentId,
            };
        }

        public async Task<EPaymentStatus> CheckPaymentAsync(PaymentModel payment, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(payment.ProviderPaymentId)) return EPaymentStatus.Failed;

            var r = await client.GetStateAsync(payment.ProviderPaymentId, ct);

            // нет связи с банком — считаем, что ещё ждём, проверим в следующий раз
            if (!r.Success) return EPaymentStatus.Pending;

            var status = r.Status;

            // Двухстадийный терминал: деньги заморожены — подтверждаем списание
            if (status == "AUTHORIZED")
            {
                var c = await client.ConfirmAsync(payment.ProviderPaymentId, ct);
                if (c.Success && !string.IsNullOrEmpty(c.Status)) status = c.Status;
            }

            return Map(status);
        }

        public async Task<EPaymentStatus> CancelAtProviderAsync(PaymentModel payment, CancellationToken ct = default)
        {
            if (string.IsNullOrEmpty(payment.ProviderPaymentId)) return EPaymentStatus.Canceled;

            // Сначала смотрим статус: Cancel по оплаченному платежу у Т-Банка — это ВОЗВРАТ денег, его делать нельзя
            var current = await CheckPaymentAsync(payment, ct);
            if (current != EPaymentStatus.Pending) return current;

            var r = await client.CancelAsync(payment.ProviderPaymentId, ct);
            if (!r.Success) return EPaymentStatus.Pending;

            var after = Map(r.Status);
            return after == EPaymentStatus.Pending ? EPaymentStatus.Canceled : after;
        }

        public Task CancelSubscriptionAsync(SubscriptionModel subscription, CancellationToken ct = default)
            => Task.CompletedTask; // рекуррентов нет

        public static EPaymentStatus Map(string status)
        {
            if (status == "CONFIRMED") return EPaymentStatus.Succeeded;
            if (CanceledStatuses.Contains(status)) return EPaymentStatus.Canceled;
            if (FailedStatuses.Contains(status)) return EPaymentStatus.Failed;
            return EPaymentStatus.Pending; // NEW, FORM_SHOWED, AUTHORIZING, 3DS_CHECKING, CONFIRMING …
        }

        private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

        private static string? FirstNotEmpty(params string?[] values) =>
            values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v))?.Trim();
    }
}
