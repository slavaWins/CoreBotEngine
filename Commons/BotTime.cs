using System.Globalization;

namespace CoreBotEngine.Commons
{
    /// <summary> В БД всё в UTC, юзеру и админу показываем локальное время бота </summary>
    public static class BotTime
    {
        public static int UtcOffsetHours { get; set; } = 7;

        public static DateTime ToLocal(DateTime utc) => utc.AddHours(UtcOffsetHours);

        public static DateTime LocalNow => ToLocal(DateTime.UtcNow);

        public static DateOnly LocalToday => DateOnly.FromDateTime(LocalNow);

        /// <summary> Начало локального дня (daysAgo дней назад) в UTC — для выборок из БД </summary>
        public static DateTime LocalDayStartUtc(int daysAgo = 0)
        {
            var start = LocalNow.Date.AddDays(-daysAgo).AddHours(-UtcOffsetHours);
            return DateTime.SpecifyKind(start, DateTimeKind.Utc);
        }

        public static string Format(DateTime utc) => ToLocal(utc).ToString("dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture);

        public static string FormatDate(DateTime utc) => ToLocal(utc).ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);
    }

    public static class MoneyFormat
    {
        public static string Format(decimal amount, string? currency)
        {
            return (currency ?? "RUB").ToUpperInvariant() switch
            {
                "RUB" => amount.ToString("0.##", CultureInfo.InvariantCulture) + " ₽",
                "XTR" => amount.ToString("0", CultureInfo.InvariantCulture) + " ⭐",
                var c => amount.ToString("0.##", CultureInfo.InvariantCulture) + " " + c,
            };
        }
    }
}
