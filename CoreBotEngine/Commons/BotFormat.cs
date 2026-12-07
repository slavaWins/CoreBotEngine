using System.Globalization;
using System.Text;

namespace CoreBotEngine.Commons
{
    /// <summary>
    /// Форматирование для текстов бота.
    ///   BotFormat.Number(1525)            -> "1.52к"
    ///   coins.ToShortNumber()             -> то же самое, экстеншеном
    ///   BotFormat.ProgressBar(3, 6, 6)    -> "🟩🟩🟩⬜⬜⬜"
    /// </summary>
    public static class BotFormat
    {
        #region Числа

        /// <summary>
        /// Короткая запись числа: 1 -> "1", 151 -> "151", 1525 -> "1.52к", 2000000 -> "2кк", 3.4e9 -> "3.4ккк".
        /// Дробная часть обрезается, а не округляется (999999 -> "999.99к", а не "1000к").
        /// </summary>
        /// <param name="decimals">Сколько знаков после точки максимум (лишние нули отбрасываются)</param>
        /// <param name="suffix">Буква тысячи. По умолчанию русская "к", можно "k"</param>
        public static string Number(decimal value, int decimals = 2, string suffix = "к")
        {
            decimals = Math.Clamp(decimals, 0, 6);

            var sign = value < 0 ? "-" : "";
            var abs = Math.Abs(value);

            var tier = 0;
            while (abs >= 1000m)
            {
                abs /= 1000m;
                tier++;
            }

            var factor = Pow10(decimals);
            var cut = Math.Truncate(abs * factor) / factor;

            var format = decimals == 0 ? "0" : "0." + new string('#', decimals);
            var text = cut.ToString(format, CultureInfo.InvariantCulture);

            // -0.001 после обрезки превращается в "0" — без минуса
            if (text == "0") sign = "";

            return sign + text + Repeat(suffix, tier);
        }

        public static string Number(long value, int decimals = 2, string suffix = "к") => Number((decimal)value, decimals, suffix);

        public static string Number(int value, int decimals = 2, string suffix = "к") => Number((decimal)value, decimals, suffix);

        public static string Number(double value, int decimals = 2, string suffix = "к")
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return value.ToString(CultureInfo.InvariantCulture);

            // decimal держит до ~7.9e28 — дальше считаем в double
            if (Math.Abs(value) < 7e28) return Number((decimal)value, decimals, suffix);

            var tier = (int)Math.Floor(Math.Log10(Math.Abs(value)) / 3);
            var scaled = value / Math.Pow(1000, tier);
            return scaled.ToString("0.##", CultureInfo.InvariantCulture) + Repeat(suffix, tier);
        }

        public static string ToShortNumber(this long value, int decimals = 2, string suffix = "к") => Number(value, decimals, suffix);

        public static string ToShortNumber(this int value, int decimals = 2, string suffix = "к") => Number(value, decimals, suffix);

        public static string ToShortNumber(this double value, int decimals = 2, string suffix = "к") => Number(value, decimals, suffix);

        public static string ToShortNumber(this decimal value, int decimals = 2, string suffix = "к") => Number(value, decimals, suffix);

        #endregion

        #region Прогресс-бар

        /// <summary>
        /// Прогресс-бар из эмодзи.
        ///   ProgressBar(3, 6, 6, "⭐", "☆")   -> "⭐⭐⭐☆☆☆"
        ///   ProgressBar(50, 100, 10)          -> "🟩🟩🟩🟩🟩⬜⬜⬜⬜⬜"
        /// Заполненных = floor(value / max * length): полный бар только при 100%.
        /// value за пределами 0..max обрезается. max &lt;= 0 — бар полный, если value &gt; 0.
        /// </summary>
        /// <param name="length">Сколько эмодзи всего</param>
        /// <param name="filled">Эмодзи "есть"</param>
        /// <param name="empty">Эмодзи "нет"</param>
        public static string ProgressBar(double value, double max, int length = 10, string filled = "🟩", string empty = "⬜")
        {
            if (length <= 0) return "";

            var count = FilledCount(value, max, length);
            return Repeat(filled, count) + Repeat(empty, length - count);
        }

        public static string ProgressBar(long value, long max, int length = 10, string filled = "🟩", string empty = "⬜")
            => ProgressBar((double)value, (double)max, length, filled, empty);

        /// <summary> Сколько ячеек бара будет заполнено </summary>
        public static int FilledCount(double value, double max, int length)
        {
            if (length <= 0) return 0;

            double ratio;
            if (double.IsNaN(value) || double.IsNaN(max)) ratio = 0;
            else if (max <= 0) ratio = value > 0 ? 1 : 0;
            else ratio = Math.Clamp(value / max, 0, 1);

            // 1e-9 — чтобы 0.3 * 10 = 2.9999999 не превратилось в 2
            return Math.Clamp((int)Math.Floor(ratio * length + 1e-9), 0, length);
        }

        /// <summary> Процент целым числом: Percent(1, 3) -> "33%" </summary>
        public static string Percent(double value, double max)
        {
            if (max <= 0 || double.IsNaN(value) || double.IsNaN(max)) return "0%";
            var p = Math.Clamp(value / max, 0, 1) * 100;
            return ((int)Math.Floor(p + 1e-9)).ToString(CultureInfo.InvariantCulture) + "%";
        }

        #endregion

        #region Время

        /// <summary>
        /// Длительность коротко: 7 с, 1 мин 5 с, 2 ч 5 мин, 3 д 4 ч. Секунды округляются вверх (0.2 с -> "1 с").
        /// </summary>
        public static string Duration(TimeSpan span)
        {
            var total = (long)Math.Ceiling(Math.Max(0, span.TotalSeconds));
            if (total < 60) return total + " с";

            long d = total / 86400, h = total % 86400 / 3600, m = total % 3600 / 60, s = total % 60;

            if (d > 0) return h > 0 ? $"{d} д {h} ч" : $"{d} д";
            if (h > 0) return m > 0 ? $"{h} ч {m} мин" : $"{h} ч";
            return s > 0 ? $"{m} мин {s} с" : $"{m} мин";
        }

        #endregion

        private static string Repeat(string s, int count)
        {
            if (count <= 0 || string.IsNullOrEmpty(s)) return "";

            var sb = new StringBuilder(s.Length * count);
            for (var i = 0; i < count; i++) sb.Append(s);
            return sb.ToString();
        }

        private static decimal Pow10(int n)
        {
            var r = 1m;
            for (var i = 0; i < n; i++) r *= 10m;
            return r;
        }
    }
}
