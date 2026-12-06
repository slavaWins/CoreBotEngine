using System.Globalization;
using System.Text.RegularExpressions;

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

        #region Локальное время игрока (bot_users.UtcOffsetMinutes, выбирается в LocalTimeRoom)

        /// <summary> Сдвиг бота по умолчанию в минутах — для игроков, которые время не указали </summary>
        public static int DefaultOffsetMinutes => UtcOffsetHours * 60;

        /// <summary> Самый западный и самый восточный пояса на Земле: GMT-12 … GMT+14 </summary>
        public const int MinOffsetMinutes = -12 * 60;
        public const int MaxOffsetMinutes = 14 * 60;

        public static bool IsValidOffset(int minutes) => minutes is >= MinOffsetMinutes and <= MaxOffsetMinutes;

        /// <summary> UTC -> локальное время игрока. offsetMinutes = null — время бота (UtcOffsetHours) </summary>
        public static DateTime ToLocal(DateTime utc, int? offsetMinutes) => utc.AddMinutes(offsetMinutes ?? DefaultOffsetMinutes);

        /// <summary> Сейчас у игрока. В воркерах: BotTime.LocalNowFor(user.UtcOffsetMinutes) </summary>
        public static DateTime LocalNowFor(int? offsetMinutes) => ToLocal(DateTime.UtcNow, offsetMinutes);

        public static DateOnly LocalTodayFor(int? offsetMinutes) => DateOnly.FromDateTime(LocalNowFor(offsetMinutes));

        /// <summary> Начало сегодняшнего дня игрока в UTC — для выборок "за сегодня" по его часам </summary>
        public static DateTime LocalDayStartUtcFor(int? offsetMinutes, int daysAgo = 0)
        {
            var offset = offsetMinutes ?? DefaultOffsetMinutes;
            var start = LocalNowFor(offset).Date.AddDays(-daysAgo).AddMinutes(-offset);
            return DateTime.SpecifyKind(start, DateTimeKind.Utc);
        }

        /// <summary> "14:05" </summary>
        public static string FormatTime(DateTime local) => local.ToString("HH:mm", CultureInfo.InvariantCulture);

        /// <summary> 420 -> "GMT+7", 330 -> "GMT+5:30", -180 -> "GMT-3", 0 -> "GMT" </summary>
        public static string FormatOffset(int minutes)
        {
            if (minutes == 0) return "GMT";
            var sign = minutes > 0 ? "+" : "-";
            var abs = Math.Abs(minutes);
            return abs % 60 == 0 ? $"GMT{sign}{abs / 60}" : $"GMT{sign}{abs / 60}:{abs % 60:00}";
        }

        private static readonly Regex HourRegex = new(
            @"^\s*(\d{1,2})(?:\s*(?:ч|час|часа|часов|h)\.?)?(?:\s*[:.]\s*(\d{2}))?\s*$",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        /// <summary>
        /// Игрок написал, который у него час: "14", "9", "14 ч", "14 часов" (и "14:05" — минуты не важны) -> 0..23.
        /// null — не похоже на час ("абв", "25", "14:99", "1405").
        /// </summary>
        public static int? ParseHour(string? text)
        {
            var m = HourRegex.Match(text ?? "");
            if (!m.Success) return null;

            var hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            if (hour > 23) return null;
            if (m.Groups[2].Success && int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) > 59) return null;

            return hour;
        }

        /// <summary> Сдвиг от UTC по часу на часах игрока (минуты — как в UTC, т.е. целые пояса). null — не час </summary>
        public static int? OffsetFromLocalHour(string? text, DateTime? utcNow = null)
        {
            var hour = ParseHour(text);
            return hour == null ? null : OffsetFromLocalTime(hour.Value.ToString(CultureInfo.InvariantCulture), utcNow);
        }

        private static readonly Regex TimeRegex = new(@"^\s*(\d{1,2})(?:\s*[:.\-\s]\s*(\d{2}))?\s*$", RegexOptions.Compiled);

        /// <summary>
        /// Игрок написал, сколько у него на часах ("14:05", "14.05", "14 05", "14") -> сдвиг от UTC в минутах,
        /// округлённый до 15 минут (так считаются все пояса мира). null — не похоже на время.
        /// </summary>
        public static int? OffsetFromLocalTime(string text, DateTime? utcNow = null)
        {
            var m = TimeRegex.Match(text ?? "");
            if (!m.Success) return null;

            var hour = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            var minute = m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : -1;
            if (hour > 23 || minute > 59) return null;

            var now = utcNow ?? DateTime.UtcNow;

            // минуты не написали ("14") — считаем, что у игрока те же минуты, что и в UTC
            var local = hour * 60 + (minute < 0 ? now.Minute : minute);
            var diff = local - (now.Hour * 60 + now.Minute);

            // разница в пределах суток: у игрока может быть уже "завтра" или ещё "вчера".
            // Одни и те же часы бывают в двух поясах с разницей в сутки (GMT+14 и GMT-10) —
            // берём диапазон GMT-10:45 … GMT+13, он покрывает почти всех
            if (diff > 13 * 60) diff -= 24 * 60;
            if (diff < -(10 * 60 + 45)) diff += 24 * 60;

            var rounded = (int)Math.Round(diff / 15.0, MidpointRounding.AwayFromZero) * 15;
            return IsValidOffset(rounded) ? rounded : null;
        }

        #endregion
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
