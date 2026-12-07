using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Tests
{
    public class SettingsTests
    {
        [Fact]
        public void IsAdmin_ChecksListOfThatMessenger()
        {
            var admins = new BotAdminsSettings { Telegram = new() { " 100 " }, Vk = new() { "200" } };

            Assert.True(admins.IsAdmin(EMessenger.Telegram, "100"));
            Assert.True(admins.IsAdmin(EMessenger.Vk, "200"));
            Assert.False(admins.IsAdmin(EMessenger.Vk, "100"));
            Assert.False(admins.IsAdmin(EMessenger.Telegram, "200"));
        }

        [Fact]
        public void Reminder_IsActive()
        {
            Assert.True(new ReminderSettings().IsActive);
            Assert.False(new ReminderSettings { Enabled = false }.IsActive);
            Assert.False(new ReminderSettings { InactiveMinutes = 0 }.IsActive);
            Assert.False(new ReminderSettings { Text = " " }.IsActive);
        }

        [Fact]
        public void LocalTime_DefaultOffsets_AreRussia()
        {
            var offsets = new LocalTimeSettings().MainOffsetsMinutes;
            Assert.Equal(11, offsets.Count);
            Assert.Equal(120, offsets.First());
            Assert.Equal(720, offsets.Last());
        }

        [Fact]
        public void LocalTime_CustomOffsets_SortedWithoutDuplicatesAndInvalid()
        {
            var settings = new LocalTimeSettings { MainOffsetsHours = new() { 7, 3, 3, 20 } };
            Assert.Equal(new[] { 180, 420 }, settings.MainOffsetsMinutes.ToArray());
        }

        [Fact]
        public void DisplayName_Priority()
        {
            var user = new BotUserModel { Id = 5, PublicName = "Ник", FirstName = "Вася", UserName = "vasya" };
            Assert.Equal("Ник", user.DisplayName);

            user.PublicName = " ";
            Assert.Equal("Вася", user.DisplayName);

            user.FirstName = null;
            Assert.Equal("vasya", user.DisplayName);

            user.UserName = null;
            Assert.Equal("#5", user.DisplayName);
        }
    }
}
