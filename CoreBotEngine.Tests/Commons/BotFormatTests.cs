using CoreBotEngine.Commons;

namespace CoreBotEngine.Tests
{
    public class BotFormatTests
    {
        [Theory]
        [InlineData(0L, "0")]
        [InlineData(151L, "151")]
        [InlineData(999L, "999")]
        [InlineData(1000L, "1к")]
        [InlineData(1525L, "1.52к")]
        [InlineData(999_999L, "999.99к")] // обрезаем, а не округляем
        [InlineData(2_000_000L, "2кк")]
        [InlineData(3_400_000_000L, "3.4ккк")]
        [InlineData(-1525L, "-1.52к")]
        public void Number_Short(long value, string expected) => Assert.Equal(expected, BotFormat.Number(value));

        [Fact]
        public void Number_DecimalsAndSuffix()
        {
            Assert.Equal("1.5k", BotFormat.Number(1525, 1, "k"));
            Assert.Equal("1к", BotFormat.Number(1999, 0));
        }

        [Fact]
        public void Number_TinyNegative_HasNoMinus() => Assert.Equal("0", BotFormat.Number(-0.001d));

        [Fact]
        public void Number_DoubleBeyondDecimalRange()
        {
            Assert.Equal("5" + new string('к', 10), BotFormat.Number(5e30));
            Assert.Equal("NaN", BotFormat.Number(double.NaN));
        }

        [Fact]
        public void ToShortNumber_SameAsNumber()
        {
            Assert.Equal("1.52к", 1525.ToShortNumber());
            Assert.Equal("1.52к", 1525L.ToShortNumber());
            Assert.Equal("1.52к", 1525m.ToShortNumber());
            Assert.Equal("1.52к", 1525d.ToShortNumber());
        }

        [Fact]
        public void ProgressBar_Draws()
        {
            Assert.Equal("⭐⭐⭐☆☆☆", BotFormat.ProgressBar(3, 6, 6, "⭐", "☆"));
            Assert.Equal("🟩🟩🟩🟩🟩⬜⬜⬜⬜⬜", BotFormat.ProgressBar(50, 100));
            Assert.Equal("", BotFormat.ProgressBar(1, 2, 0));
        }

        [Theory]
        [InlineData(0.3, 1, 3)]     // 0.3 * 10 не превращается в 2
        [InlineData(99, 100, 9)]    // полный бар только при 100%
        [InlineData(100, 100, 10)]
        [InlineData(200, 100, 10)]
        [InlineData(-5, 100, 0)]
        [InlineData(5, 0, 10)]
        [InlineData(0, 0, 0)]
        [InlineData(double.NaN, 100, 0)]
        public void FilledCount_OfTen(double value, double max, int expected) =>
            Assert.Equal(expected, BotFormat.FilledCount(value, max, 10));

        [Theory]
        [InlineData(1, 3, "33%")]
        [InlineData(999, 1000, "99%")]
        [InlineData(5, 3, "100%")]
        [InlineData(1, 0, "0%")]
        public void Percent_Floors(double value, double max, string expected) => Assert.Equal(expected, BotFormat.Percent(value, max));

        [Theory]
        [InlineData(-5, "0 с")]
        [InlineData(0, "0 с")]
        [InlineData(0.2, "1 с")]
        [InlineData(7, "7 с")]
        [InlineData(59.5, "1 мин")]
        [InlineData(65, "1 мин 5 с")]
        [InlineData(3600, "1 ч")]
        [InlineData(7500, "2 ч 5 мин")]
        [InlineData(86400, "1 д")]
        [InlineData(273600, "3 д 4 ч")]
        public void Duration_Short(double seconds, string expected) =>
            Assert.Equal(expected, BotFormat.Duration(TimeSpan.FromSeconds(seconds)));

        [Fact]
        public void Money_Format()
        {
            Assert.Equal("199 ₽", MoneyFormat.Format(199m, "RUB"));
            Assert.Equal("199.5 ₽", MoneyFormat.Format(199.50m, null));
            Assert.Equal("50 ⭐", MoneyFormat.Format(50m, "xtr"));
            Assert.Equal("9.99 USD", MoneyFormat.Format(9.99m, "usd"));
        }
    }
}
