using CoreBotEngine.Ai;
using CoreBotEngine.Commons;
using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Profile;

namespace CoreBotEngine.Tests
{
    /// <summary> Без БД: репозиторий нужен только для проверки занятости логина (см. Db/RepositoryTests) </summary>
    public class ProfileServiceTests
    {
        private static ProfileService Service(ProfileSettings? settings = null) => new(
            settings ?? new ProfileSettings { LoginChangeEnabled = true },
            new ContentModerationService(new AiModelService(FakeHttp.Broken(), new AiSettings()), new ModerationSettings { UseAi = false }),
            users: null!);

        [Theory]
        [InlineData("  Вася   Пупкин ", "Вася Пупкин")]
        [InlineData("a\t\nb", "a b")]
        [InlineData(null, "")]
        public void NormalizeSpaces(string? input, string expected) => Assert.Equal(expected, ProfileService.NormalizeSpaces(input));

        [Theory]
        [InlineData("Вася")]
        [InlineData("Dr. Who-2_0")]
        public void PublicName_Valid(string name) => Assert.Null(Service().ValidatePublicName(new BotUserModel(), name, out _));

        [Theory]
        [InlineData("я")]                       // коротко
        [InlineData("ОченьДлинноеИмяИгрока1")]  // 22 символа
        [InlineData("Вася!")]
        [InlineData("-Вася")]
        [InlineData("12345")]                   // ни одной буквы
        [InlineData("Текущее")]                 // и так это имя
        public void PublicName_Invalid(string name) =>
            Assert.NotNull(Service().ValidatePublicName(new BotUserModel { PublicName = "Текущее" }, name, out _));

        [Fact]
        public async Task ChangePublicName_SpendsDailyLimit()
        {
            var user = new BotUserModel();
            var service = Service();

            var first = await service.ChangePublicNameAsync(user, "  Вася  ");
            Assert.True(first.IsSuccess);
            Assert.Equal("Вася", user.PublicName);
            Assert.Equal(0, service.PublicNameChangesLeft(user));

            var second = await service.ChangePublicNameAsync(user, "Петя");
            Assert.False(second.IsSuccess);
            Assert.Contains("1 раз в сутки", second.Message);
            Assert.Equal("Вася", user.PublicName);
        }

        [Fact]
        public async Task ChangePublicName_FailedModeration_DoesNotSpendLimit()
        {
            var user = new BotUserModel();
            var service = Service();

            Assert.False((await service.ChangePublicNameAsync(user, "Админ")).IsSuccess);
            Assert.Null(user.PublicName);
            Assert.Equal(1, service.PublicNameChangesLeft(user));
        }

        [Fact]
        public async Task ChangePublicName_LimitResetsNextDay()
        {
            var user = new BotUserModel { PublicNameChangesDay = BotTime.LocalToday.AddDays(-1), PublicNameChangesCount = 5 };

            Assert.True((await Service().ChangePublicNameAsync(user, "Вася")).IsSuccess);
            Assert.Equal(1, user.PublicNameChangesCount);
        }

        [Fact]
        public void LimitMessage_Declension()
        {
            var user = new BotUserModel { PublicNameChangesDay = BotTime.LocalToday, PublicNameChangesCount = 100 };

            string Error(int perDay) => Service(new ProfileSettings { PublicNameChangesPerDay = perDay }).ValidatePublicName(user, "Вася", out _)!;

            Assert.Contains("2 раза в сутки", Error(2));
            Assert.Contains("5 раз в сутки", Error(5));
            Assert.Contains("12 раз в сутки", Error(12));
        }

        [Fact]
        public void Login_Normalized()
        {
            Assert.Null(Service().ValidateLogin(new BotUserModel(), " @Vasya_1 ", out var login));
            Assert.Equal("vasya_1", login);
        }

        [Theory]
        [InlineData("ab")]
        [InlineData("1abc")]
        [InlineData("вася")]
        [InlineData("va sya")]
        [InlineData("Current")] // и так этот логин
        public void Login_Invalid(string login) =>
            Assert.NotNull(Service().ValidateLogin(new BotUserModel { Login = "current" }, login, out _));

        [Fact]
        public void Login_DisabledByDefault() =>
            Assert.NotNull(Service(new ProfileSettings()).ValidateLogin(new BotUserModel(), "vasya", out _));
    }
}
