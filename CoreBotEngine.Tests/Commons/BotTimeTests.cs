using CoreBotEngine.Commons;

namespace CoreBotEngine.Tests
{
    /// <summary> BotTime.UtcOffsetHours — static, в тестах его не меняем (по умолчанию GMT+7) </summary>
    public class BotTimeTests
    {
        private static DateTime Utc(int hour, int minute) => new(2026, 1, 15, hour, minute, 0, DateTimeKind.Utc);

        [Theory]
        [InlineData(0, "GMT")]
        [InlineData(420, "GMT+7")]
        [InlineData(330, "GMT+5:30")]
        [InlineData(-180, "GMT-3")]
        [InlineData(-210, "GMT-3:30")]
        public void FormatOffset(int minutes, string expected) => Assert.Equal(expected, BotTime.FormatOffset(minutes));

        [Theory]
        [InlineData(-720, true)]
        [InlineData(840, true)]
        [InlineData(-721, false)]
        [InlineData(841, false)]
        public void IsValidOffset(int minutes, bool expected) => Assert.Equal(expected, BotTime.IsValidOffset(minutes));

        [Theory]
        [InlineData("0", 0)]
        [InlineData("9", 9)]
        [InlineData(" 14 ", 14)]
        [InlineData("14 ч", 14)]
        [InlineData("14 часов", 14)]
        [InlineData("14:05", 14)]
        [InlineData("23", 23)]
        public void ParseHour_Valid(string text, int expected) => Assert.Equal((int?)expected, BotTime.ParseHour(text));

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("абв")]
        [InlineData("24")]
        [InlineData("14:99")]
        [InlineData("1405")]
        [InlineData("-5")]
        public void ParseHour_Invalid(string? text) => Assert.Null(BotTime.ParseHour(text));

        [Theory]
        [InlineData("17:00", 10, 0, 420)]
        [InlineData("17.00", 10, 0, 420)]
        [InlineData("17 00", 10, 0, 420)]
        [InlineData("17:05", 10, 0, 420)]  // часы спешат — округляем до 15 минут
        [InlineData("15:30", 10, 0, 330)]
        [InlineData("10:00", 10, 0, 0)]
        [InlineData("7:00", 10, 0, -180)]
        [InlineData("17", 10, 25, 420)]    // без минут — минуты как в UTC
        [InlineData("03:00", 20, 0, 420)]  // у игрока уже завтра
        [InlineData("23:00", 2, 0, -180)]  // у игрока ещё вчера
        [InlineData("23:00", 10, 0, 780)]  // граница: GMT+13, а не GMT-11
        public void OffsetFromLocalTime_Valid(string text, int utcHour, int utcMinute, int expected) =>
            Assert.Equal((int?)expected, BotTime.OffsetFromLocalTime(text, Utc(utcHour, utcMinute)));

        [Theory]
        [InlineData("24:00")]
        [InlineData("17:60")]
        [InlineData("вечер")]
        public void OffsetFromLocalTime_Invalid(string text) => Assert.Null(BotTime.OffsetFromLocalTime(text, Utc(10, 0)));

        [Fact]
        public void OffsetFromLocalHour_IgnoresMinutes()
        {
            Assert.Equal((int?)420, BotTime.OffsetFromLocalHour("17:05", Utc(10, 50)));
            Assert.Null(BotTime.OffsetFromLocalHour("не час", Utc(10, 50)));
        }

        [Fact]
        public void ToLocal_PlayerOffset_OrBotDefault()
        {
            var utc = Utc(10, 0);
            Assert.Equal(utc.AddMinutes(330), BotTime.ToLocal(utc, 330));
            Assert.Equal(utc.AddHours(BotTime.UtcOffsetHours), BotTime.ToLocal(utc, null));
        }

        [Fact]
        public void Format_UsesBotLocalTime()
        {
            var utc = new DateTime(2026, 12, 6, 20, 30, 0, DateTimeKind.Utc);
            Assert.Equal("07.12.2026 03:30", BotTime.Format(utc));
            Assert.Equal("07.12.2026", BotTime.FormatDate(utc));
        }

        [Theory]
        [InlineData(-600)]
        [InlineData(0)]
        [InlineData(330)]
        [InlineData(840)]
        public void LocalDayStartUtcFor_IsPlayerMidnight(int offset)
        {
            var before = DateTime.UtcNow;
            var start = BotTime.LocalDayStartUtcFor(offset);
            var after = DateTime.UtcNow;

            Assert.Equal(DateTimeKind.Utc, start.Kind);
            Assert.Equal(TimeSpan.Zero, start.AddMinutes(offset).TimeOfDay);
            Assert.True(start <= after);
            Assert.True(start > before.AddDays(-1));
        }
    }
}
