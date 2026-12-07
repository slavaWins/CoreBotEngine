using CoreBotEngine.Ai;
using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Messengers;
using CoreBotEngine.Profile;
using CoreBotEngine.Saves;

namespace CoreBotEngine.Tests
{
    public class RepositoryTests
    {
        public class TestSave : BasePlayerSaveContract
        {
            public long Coins { get; set; } = 100;
        }

        public class OtherSave : BasePlayerSaveContract;

        private readonly TestDb _db = new();

        private BotUserRepository Users() => new(_db, _db.NoCache);

        private PlayerSaveService Saves() => new(new PlayerSaveRepository(_db), _db.NoCache);

        #region Юзеры

        [Fact]
        public async Task FindOrCreate_CreatesOnce()
        {
            var msg = new BotIncomingMessage { Messenger = EMessenger.Telegram, UserId = "77", ChatId = "10" };

            var (created, isNew) = await Users().FindOrCreateAsync(msg, new FakeMessengerClient(), "HomeRoom");
            Assert.True(isNew);
            Assert.Equal("HomeRoom", created.Room);
            Assert.Equal("Имя", created.FirstName); // в сообщении имени не было — спросили у мессенджера

            msg.ChatId = "20";
            var (found, isNewAgain) = await Users().FindOrCreateAsync(msg, new FakeMessengerClient(), "HomeRoom");
            Assert.False(isNewAgain);
            Assert.Equal(created.Id, found.Id);
            Assert.Equal("20", found.ChatId);
        }

        [Fact]
        public async Task GetForReminder_OnlyInactiveAndNotRemindedYet()
        {
            var now = DateTime.UtcNow;

            Task Add(string id, int inactiveDays, int? remindedDaysAgo = null, bool blocked = false) => _db.AddAsync(new BotUserModel
            {
                ExternalId = id,
                Login = id,
                LastActivityAt = now.AddDays(-inactiveDays),
                ReminderSentAt = remindedDaysAgo == null ? null : now.AddDays(-remindedDaysAgo.Value),
                IsBlocked = blocked,
            });

            await Add("active", 1);
            await Add("inactive", 5);
            await Add("reminded", 10, remindedDaysAgo: 6);
            await Add("returned", 7, remindedDaysAgo: 20); // после напоминания заходил и снова пропал
            await Add("blocked", 10, blocked: true);

            var list = await Users().GetForReminderAsync(now.AddDays(-4), 10);

            Assert.Equal(new[] { "returned", "inactive" }, list.Select(x => x.ExternalId).ToArray());
        }

        [Fact]
        public async Task ChangeLogin_Taken_Fails()
        {
            await _db.AddAsync(new BotUserModel { ExternalId = "1", Login = "vasya" });
            var user = await _db.AddAsync(new BotUserModel { ExternalId = "2", Login = "petya" });

            var profile = new ProfileService(
                new ProfileSettings { LoginChangeEnabled = true },
                new ContentModerationService(new AiModelService(FakeHttp.Broken(), new AiSettings()), new ModerationSettings { UseAi = false }),
                Users());

            Assert.False((await profile.ChangeLoginAsync(user, "@Vasya")).IsSuccess);
            Assert.Equal("petya", user.Login);
            Assert.Equal(1, profile.LoginChangesLeft(user));

            Assert.True((await profile.ChangeLoginAsync(user, "kolya")).IsSuccess);
            Assert.Equal("kolya", user.Login);
        }

        #endregion

        #region Настройки

        [Fact]
        public async Task Settings_SetAndGet()
        {
            var settings = new BotSettingsRepository(_db);
            Assert.Equal("по умолчанию", await settings.GetValueAsync("k", "по умолчанию"));

            await settings.SetValueAsync("k", "1");
            await settings.SetValueAsync("k", "25");

            Assert.True(await settings.ExistsAsync("k"));
            Assert.Equal(25, await settings.GetIntAsync("k", 0));
        }

        #endregion

        #region Сейвы

        [Fact]
        public async Task Save_New_GetsDefaults_AndPersistsAfterFlush()
        {
            var saves = Saves();
            var save = await saves.GetAsync<TestSave>(1);
            Assert.Equal(100, save.Coins);
            Assert.Equal(1L, save.UserId);

            save.Coins = 250;
            Assert.Equal(100, (await Saves().GetAsync<TestSave>(1)).Coins); // без Flush в БД ничего нет

            await saves.FlushAsync();
            Assert.Equal(250, (await Saves().GetAsync<TestSave>(1)).Coins);
            Assert.Single(await _db.AllAsync<PlayerSaveModel>());
        }

        [Theory]
        [InlineData("{}")]
        [InlineData("{битый json")]
        public async Task Save_OldOrBroken_GetsDefaults(string json)
        {
            await _db.AddAsync(new PlayerSaveModel { BotUserId = 1, Json = json });
            Assert.Equal(100, (await Saves().GetAsync<TestSave>(1)).Coins);
        }

        [Fact]
        public async Task Save_SameInstanceInScope_OtherTypeThrows()
        {
            var saves = Saves();
            Assert.Same(await saves.GetAsync<TestSave>(1), await saves.GetAsync<TestSave>(1));
            await Assert.ThrowsAsync<InvalidOperationException>(() => saves.GetAsync<OtherSave>(1));
        }

        #endregion
    }
}
