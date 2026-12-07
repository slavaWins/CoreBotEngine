using CoreBotEngine.Commons;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using System.Globalization;
using System.Text;

namespace CoreBotEngine.Analytics
{
    /// <summary>
    /// Отчёт "Аналитика чат-бота" для админки: онлайн и счётчики по дням с прогресс-барами.
    /// Названия — BotEngineOptions.AnalyticsMetrics. Ключ без названия тоже попадёт в отчёт, если по нему есть данные.
    /// </summary>
    public class AnalyticsReport(AnalyticsService analytics, BotUserRepository users, BotEngineOptions options)
    {
        private const int BarLength = 10;

        /// <summary> Запас до лимита сообщения (MessengerTextHelper.MaxTextLength = 4000) </summary>
        private const int MaxMessageLength = 3800;

        /// <summary> Готовые тексты сообщений: длинный отчёт разбит по метрикам </summary>
        public async Task<List<string>> BuildAsync(int days, CancellationToken ct = default)
        {
            var sections = new List<string>
            {
                "Аналитика чат-бота",
                $"📈 Онлайн за период 7 мин. {await OnlineAsync(TimeSpan.FromMinutes(7), ct)} онлайн",
                $"📈 Онлайн за период 1 дн. {await OnlineAsync(TimeSpan.FromDays(1), ct)} онлайн",
            };

            var byKey = (await analytics.GetAllAsync(days, ct)).ToLookup(x => x.Key);

            var metrics = options.AnalyticsMetrics.DistinctBy(x => x.Key).ToList();
            var known = metrics.Select(x => x.Key).ToHashSet();
            metrics.AddRange(byKey.Select(x => x.Key).Where(k => !known.Contains(k)).Order().Select(k => new AnalyticsMetric(k, k)));

            foreach (var m in metrics) sections.Add(RenderMetric(m, byKey[m.Key].ToList(), days));

            return Split(sections);
        }

        /// <summary> Сколько игроков писали боту за последнее время </summary>
        private Task<int> OnlineAsync(TimeSpan period, CancellationToken ct)
        {
            var since = DateTime.UtcNow - period;
            return users.GetDbSet().AsNoTracking().CountAsync(x => x.LastActivityAt >= since, ct);
        }

        /// <summary> Название[ключ] и строки "█████▒▒▒▒▒  8  |  25.05". Бар — относительно максимума за период </summary>
        public static string RenderMetric(AnalyticsMetric metric, IReadOnlyCollection<AnalyticsModel> rows, int days)
        {
            var title = $"📈 {metric.Title}[{metric.Key}] за период {days} дн.";
            if (rows.Count == 0) return title + " — Нет данных";

            var max = rows.Max(x => x.Value);
            var sb = new StringBuilder(title);

            foreach (var row in rows.OrderBy(x => x.Day))
            {
                sb.Append('\n').Append(Bar(row.Value, max))
                  .Append("  ").Append(row.Value)
                  .Append("  |  ").Append(row.Day.ToString("dd.MM", CultureInfo.InvariantCulture));
            }

            return sb.ToString();
        }

        private static string Bar(long value, long max)
        {
            var filled = BotFormat.FilledCount(value, max, BarLength);
            if (value > 0 && filled == 0) filled = 1; // хоть одно событие — уже видно

            return new string('█', filled) + new string('▒', BarLength - filled);
        }

        private static List<string> Split(List<string> sections)
        {
            var result = new List<string>();
            var sb = new StringBuilder();

            foreach (var section in sections)
            {
                if (sb.Length > 0 && sb.Length + section.Length + 2 > MaxMessageLength)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                }

                if (sb.Length > 0) sb.Append("\n\n");
                sb.Append(section);
            }

            if (sb.Length > 0) result.Add(sb.ToString());
            return result;
        }
    }
}
