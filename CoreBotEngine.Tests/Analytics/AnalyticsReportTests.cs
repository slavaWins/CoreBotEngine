using CoreBotEngine.Analytics;

namespace CoreBotEngine.Tests
{
    public class AnalyticsReportTests
    {
        private static readonly AnalyticsMetric Metric = new("user.reg", "Новые игроки");

        [Fact]
        public void RenderMetric_NoData() =>
            Assert.Equal("📈 Новые игроки[user.reg] за период 7 дн. — Нет данных",
                AnalyticsReport.RenderMetric(Metric, new List<AnalyticsModel>(), 7));

        [Fact]
        public void RenderMetric_SortedByDay_BarRelativeToMax()
        {
            var rows = new List<AnalyticsModel>
            {
                new() { Key = "user.reg", Day = new DateOnly(2026, 5, 26), Value = 1 }, // хоть одно событие — уже видно
                new() { Key = "user.reg", Day = new DateOnly(2026, 5, 25), Value = 100 },
            };

            Assert.Equal(
                "📈 Новые игроки[user.reg] за период 7 дн."
                + "\n██████████  100  |  25.05"
                + "\n█▒▒▒▒▒▒▒▒▒  1  |  26.05",
                AnalyticsReport.RenderMetric(Metric, rows, 7));
        }
    }
}
