using CoreBotEngine.Commons;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Admin
{
    public class AdminStats
    {
        public int UsersTotal { get; set; }
        public Dictionary<EMessenger, int> UsersByMessenger { get; set; } = new();
        public int UsersNewToday { get; set; }
        public int UsersNew7d { get; set; }
        public int UsersNew30d { get; set; }
        public int UsersActive24h { get; set; }

        public int SubsActive { get; set; }
        public int SubsCanceledButAlive { get; set; }
        public Dictionary<string, int> SubsByTariff { get; set; } = new();

        public int PaymentsToday { get; set; }
        public decimal PaymentsTodaySum { get; set; }
        public int Payments7d { get; set; }
        public decimal Payments7dSum { get; set; }
        public int Payments30d { get; set; }
        public decimal Payments30dSum { get; set; }
        public decimal PaymentsTotalSum { get; set; }
        public int PaymentsPending24h { get; set; }

        public int MessagesInToday { get; set; }
    }

    public record FunnelStep(string Title, int Count);

    public class FunnelReport
    {
        public string PeriodTitle { get; set; } = "";
        public int NewUsers { get; set; }
        public List<FunnelStep> Steps { get; set; } = new();
    }

    /// <summary> [███░░░░░░░] 30% </summary>
    public static class ProgressBar
    {
        public static string Render(int value, int total, int width = 10)
        {
            double ratio = total > 0 ? Math.Clamp((double)value / total, 0, 1) : 0;
            int filled = (int)Math.Round(ratio * width, MidpointRounding.AwayFromZero);
            if (value > 0 && filled == 0) filled = 1; // хоть один — уже видно

            return "[" + new string('█', filled) + new string('░', width - filled) + "] " + (int)Math.Round(ratio * 100) + "%";
        }
    }

    public record AdminPaymentRow(long Id, string User, EMessenger Messenger, string TariffKey, decimal Amount, string Currency, string ProviderKey, DateTime PaidAt);

    public class AdminStatsService(
        BotUserRepository users,
        SubscriptionRepository subs,
        PaymentRepository payments,
        BotMessageLogRepository messages,
        BotEventRepository events)
    {
        /// <summary>
        /// Воронка по когорте: юзеры, зарегавшиеся за период -> сколько из них дошли до каждого шага (за всё время).
        /// daysBack: 0 — сегодня, 6 — последние 7 дней, 29 — 30 дней
        /// </summary>
        public async Task<FunnelReport> GetFunnelAsync(int daysBack, CancellationToken ct = default)
        {
            var since = BotTime.LocalDayStartUtc(daysBack);

            // один контекст на все таблицы, иначе EF не сможет сджойнить
            var db = events.GetDbContext();
            var cohort = db.bot_users.AsNoTracking().Where(u => u.CreatedAt >= since).Select(u => u.Id);

            async Task<int> EventCount(string key) => await db.bot_events.AsNoTracking()
                .Where(e => e.Key == key && cohort.Contains(e.BotUserId))
                .CountAsync(ct);

            var report = new FunnelReport
            {
                PeriodTitle = daysBack == 0 ? "сегодня" : $"за {daysBack + 1} дн.",
                NewUsers = await cohort.CountAsync(ct),
            };

            report.Steps.Add(new FunnelStep("Увидели пейвол", await EventCount(BotEvents.PaywallShown)));
            report.Steps.Add(new FunnelStep("Открыли тарифы", await EventCount(BotEvents.TariffsOpened)));

            report.Steps.Add(new FunnelStep("Начали оплату", await db.bot_payments.AsNoTracking()
                .Where(p => cohort.Contains(p.BotUserId))
                .Select(p => p.BotUserId).Distinct().CountAsync(ct)));

            report.Steps.Add(new FunnelStep("Оплатили", await db.bot_payments.AsNoTracking()
                .Where(p => p.Status == EPaymentStatus.Succeeded && cohort.Contains(p.BotUserId))
                .Select(p => p.BotUserId).Distinct().CountAsync(ct)));

            return report;
        }

        public async Task<AdminStats> GetAsync(CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            var today = BotTime.LocalDayStartUtc(0);
            var d7 = BotTime.LocalDayStartUtc(6);
            var d30 = BotTime.LocalDayStartUtc(29);
            var h24 = now.AddHours(-24);

            var u = users.GetDbSet().AsNoTracking();
            var s = subs.GetDbSet().AsNoTracking()
                .Where(x => (x.Status == ESubscriptionStatus.Active || x.Status == ESubscriptionStatus.Canceled) && x.PaidUntil > now);
            var p = payments.GetDbSet().AsNoTracking().Where(x => x.Status == EPaymentStatus.Succeeded);

            var res = new AdminStats
            {
                UsersTotal = await u.CountAsync(ct),
                UsersNewToday = await u.CountAsync(x => x.CreatedAt >= today, ct),
                UsersNew7d = await u.CountAsync(x => x.CreatedAt >= d7, ct),
                UsersNew30d = await u.CountAsync(x => x.CreatedAt >= d30, ct),
                UsersActive24h = await u.CountAsync(x => x.LastActivityAt >= h24, ct),

                SubsActive = await s.CountAsync(ct),
                SubsCanceledButAlive = await s.CountAsync(x => x.Status == ESubscriptionStatus.Canceled, ct),

                PaymentsToday = await p.CountAsync(x => x.PaidAt >= today, ct),
                PaymentsTodaySum = await p.Where(x => x.PaidAt >= today).SumAsync(x => x.Amount, ct),
                Payments7d = await p.CountAsync(x => x.PaidAt >= d7, ct),
                Payments7dSum = await p.Where(x => x.PaidAt >= d7).SumAsync(x => x.Amount, ct),
                Payments30d = await p.CountAsync(x => x.PaidAt >= d30, ct),
                Payments30dSum = await p.Where(x => x.PaidAt >= d30).SumAsync(x => x.Amount, ct),
                PaymentsTotalSum = await p.SumAsync(x => x.Amount, ct),
                PaymentsPending24h = await payments.GetDbSet().AsNoTracking()
                    .CountAsync(x => x.Status == EPaymentStatus.Pending && x.CreatedAt >= h24, ct),

                MessagesInToday = await messages.GetDbSet().AsNoTracking()
                    .CountAsync(x => x.Direction == EMessageDirection.In && x.CreatedAt >= today, ct),
            };

            res.UsersByMessenger = await u.GroupBy(x => x.Messenger)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

            res.SubsByTariff = await s.GroupBy(x => x.TariffKey)
                .Select(g => new { g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.Key, x => x.Count, ct);

            return res;
        }

        public async Task<List<AdminPaymentRow>> LastPaymentsAsync(int take = 15, CancellationToken ct = default)
        {
            var list = await payments.GetDbSet().AsNoTracking()
                .Where(x => x.Status == EPaymentStatus.Succeeded)
                .OrderByDescending(x => x.PaidAt)
                .Take(take)
                .ToListAsync(ct);

            var userIds = list.Select(x => x.BotUserId).Distinct().ToList();
            var names = await users.GetDbSet().AsNoTracking()
                .Where(x => userIds.Contains(x.Id))
                .ToDictionaryAsync(x => x.Id, x => x, ct);

            return list.Select(x =>
            {
                names.TryGetValue(x.BotUserId, out var usr);
                return new AdminPaymentRow(x.Id, usr?.DisplayName ?? "#" + x.BotUserId, usr?.Messenger ?? EMessenger.Telegram,
                    x.TariffKey, x.Amount, x.Currency, x.ProviderKey, x.PaidAt ?? x.CreatedAt ?? DateTime.UtcNow);
            }).ToList();
        }

        public Task<List<BotUserModel>> LastUsersAsync(int take = 15, CancellationToken ct = default)
            => users.GetDbSet().AsNoTracking().OrderByDescending(x => x.Id).Take(take).ToListAsync(ct);
    }
}
