using CoreBotEngine.Admin;
using CoreBotEngine.Analytics;
using CoreBotEngine.Commons;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;
using CoreBotEngine.Payments;
using CoreBotEngine.Payments.VkDonut;
using System.Text;

namespace CoreBotEngine.Rooms
{
    public enum AdminSteps
    {
        main,
        payments,
        users,
        funnel,
        analytics,
    }

    public class AdminRoomData
    {
        /// <summary> Период воронки: 0 — сегодня, 6 — 7 дней, 29 — 30 дней </summary>
        public int FunnelDaysBack { get; set; }

        /// <summary> Период аналитики, дней </summary>
        public int AnalyticsDays { get; set; } = 30;
    }

    /// <summary> Админка. Доступна только id из Bot:Admins </summary>
    public class AdminRoom(AdminStatsService stats, TariffCatalog tariffs, AnalyticsReport analytics, VkDonutSettings vkDonut) : BaseRoomEnum<AdminSteps>
    {
        public override async Task<BotResponse> HandleAsync()
        {
            if (!IsAdmin) return await GoHome();

            if (StepIs(AdminSteps.payments)) return await Payments();
            if (StepIs(AdminSteps.users)) return await Users();
            if (StepIs(AdminSteps.funnel)) return await Funnel();
            if (StepIs(AdminSteps.analytics)) return await Analytics();

            var s = await stats.GetAsync(Ct);
            var today = await stats.GetFunnelAsync(0, Ct);
            var paidToday = today.Steps.LastOrDefault()?.Count ?? 0;

            var sb = new StringBuilder("🛠 Админка\n");
            sb.Append("\n📊 Конверсия новых сегодня в оплату:\n")
              .Append(ProgressBar.Render(paidToday, today.NewUsers))
              .Append(" (").Append(paidToday).Append(" из ").Append(today.NewUsers).Append(")\n");

            sb.Append("\n👥 Пользователи: ").Append(s.UsersTotal);
            foreach (var kv in s.UsersByMessenger) sb.Append("\n   ").Append(kv.Key == EMessenger.Telegram ? "ТГ" : "ВК").Append(": ").Append(kv.Value);
            sb.Append("\n   новых сегодня: ").Append(s.UsersNewToday);
            sb.Append("\n   за 7 дней: ").Append(s.UsersNew7d);
            sb.Append("\n   за 30 дней: ").Append(s.UsersNew30d);
            sb.Append("\n   активны за 24ч: ").Append(s.UsersActive24h);

            sb.Append("\n\n💎 Подписки активные: ").Append(s.SubsActive);
            foreach (var kv in s.SubsByTariff) sb.Append("\n   ").Append(tariffs.Title(kv.Key)).Append(": ").Append(kv.Value);
            sb.Append("\n   из них отменены (доживают): ").Append(s.SubsCanceledButAlive);

            sb.Append("\n\n💰 Оплаты");
            sb.Append("\n   сегодня: ").Append(s.PaymentsToday).Append(" на ").Append(MoneyFormat.Format(s.PaymentsTodaySum, "RUB"));
            sb.Append("\n   за 7 дней: ").Append(s.Payments7d).Append(" на ").Append(MoneyFormat.Format(s.Payments7dSum, "RUB"));
            sb.Append("\n   за 30 дней: ").Append(s.Payments30d).Append(" на ").Append(MoneyFormat.Format(s.Payments30dSum, "RUB"));
            sb.Append("\n   всего: ").Append(MoneyFormat.Format(s.PaymentsTotalSum, "RUB"));
            sb.Append("\n   не оплачены за 24ч: ").Append(s.PaymentsPending24h);

            sb.Append("\n\n🕐 ").Append(BotTime.LocalNow.ToString("dd.MM.yyyy HH:mm"));

            SetText(sb.ToString());

            if (AddButton("📊 Воронка", "funnel").Is) return await SetStep(AdminSteps.funnel);
            if (AddButton("📈 Аналитика", "analytics").Is) return await SetStep(AdminSteps.analytics);
            AddLine();
            if (AddButton("💰 Последние оплаты", "payments").Is) return await SetStep(AdminSteps.payments);
            if (AddButton("👥 Новые юзеры", "users").Is) return await SetStep(AdminSteps.users);
            AddLine();
            if (vkDonut.Enabled && Messenger == EMessenger.Vk)
            {
                if (AddButton("🧪 VK Донат", "vkdonut").Is) return await SetRoom<VkDonutTestRoom>();
                AddLine();
            }
            if (AddButton("🔄 Обновить", "refresh").Is) return await Refresh();
            if (AddButton("🏠 На главную", "back").Is) return await GoHome();

            return Response;
        }

        private async Task<BotResponse> Funnel()
        {
            var data = GetData<AdminRoomData>();

            // переключение периода
            foreach (var (title, days) in new[] { ("Сегодня", 0), ("7 дней", 6), ("30 дней", 29) })
            {
                var label = data.FunnelDaysBack == days ? "• " + title : title;
                if (AddButton(label, "period:" + days).Is)
                {
                    SetData(new AdminRoomData { FunnelDaysBack = days });
                    return await Refresh();
                }
            }

            var report = await stats.GetFunnelAsync(data.FunnelDaysBack, Ct);

            var sb = new StringBuilder("📊 Воронка — новые ").Append(report.PeriodTitle).Append('\n');
            sb.Append("\n👥 Новых пользователей: ").Append(report.NewUsers);

            if (report.NewUsers == 0)
            {
                sb.Append("\n\nЗа этот период новых пользователей нет.");
            }
            else
            {
                for (int i = 0; i < report.Steps.Count; i++)
                {
                    var step = report.Steps[i];
                    sb.Append("\n\n").Append(step.Title).Append(": ").Append(step.Count)
                      .Append('\n').Append(ProgressBar.Render(step.Count, report.NewUsers));

                    // конверсия из предыдущего шага
                    var prev = i > 0 ? report.Steps[i - 1].Count : 0;
                    if (i > 0 && prev > 0)
                    {
                        sb.Append("  (из пред. шага ").Append((int)Math.Round(100.0 * step.Count / prev)).Append("%)");
                    }
                }
            }

            sb.Append("\n\n% — от новых пользователей за период.");

            SetText(sb.ToString());

            AddLine();
            if (AddButton("🔄 Обновить", "refresh").Is) return await Refresh();
            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(AdminSteps.main);

            return Response;
        }

        private async Task<BotResponse> Analytics()
        {
            var data = GetData<AdminRoomData>();

            foreach (var days in new[] { 7, 30, 60 })
            {
                var label = data.AnalyticsDays == days ? $"• {days} дней" : $"{days} дней";
                if (AddButton(label, "period:" + days).Is)
                {
                    data.AnalyticsDays = days;
                    SetData(data);
                    return await Refresh();
                }
            }

            AddLine();
            if (AddButton("🔄 Обновить", "refresh").Is) return await Refresh();
            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(AdminSteps.main);

            // не влезло в одно сообщение — начало отдельными, последняя часть с кнопками
            var parts = await analytics.BuildAsync(data.AnalyticsDays, Ct);
            foreach (var part in parts.SkipLast(1)) await SendNowAsync(part);
            SetText(parts[^1]);

            return Response;
        }

        private async Task<BotResponse> Payments()
        {
            var list = await stats.LastPaymentsAsync(15, Ct);
            var sb = new StringBuilder("💰 Последние оплаты\n");

            if (list.Count == 0) sb.Append("\nПока нет.");

            foreach (var p in list)
            {
                sb.Append("\n").Append(BotTime.Format(p.PaidAt))
                  .Append(" | ").Append(p.Messenger == EMessenger.Telegram ? "ТГ" : "ВК")
                  .Append(" ").Append(p.User)
                  .Append(" | ").Append(tariffs.Title(p.TariffKey))
                  .Append(" | ").Append(MoneyFormat.Format(p.Amount, p.Currency))
                  .Append(" | ").Append(p.ProviderKey);
            }

            SetText(sb.ToString());

            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(AdminSteps.main);
            return Response;
        }

        private async Task<BotResponse> Users()
        {
            var list = await stats.LastUsersAsync(15, Ct);
            var sb = new StringBuilder("👥 Новые пользователи\n");

            foreach (var u in list)
            {
                sb.Append("\n#").Append(u.Id)
                  .Append(" | ").Append(u.Messenger == EMessenger.Telegram ? "ТГ" : "ВК")
                  .Append(" ").Append(u.DisplayName);
                if (!string.IsNullOrEmpty(u.UserName)) sb.Append(" @").Append(u.UserName);
                if (u.CreatedAt != null) sb.Append(" | ").Append(BotTime.Format(u.CreatedAt.Value));
            }

            SetText(sb.ToString());

            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(AdminSteps.main);
            return Response;
        }
    }
}
