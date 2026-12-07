using CoreBotEngine.Data.Models;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Tests
{
    public class BotPlayerCacheTests
    {
        private static BotUserModel User() => new() { Id = 1, Messenger = EMessenger.Vk, ExternalId = "77", FirstName = "Вася" };

        [Fact]
        public void User_ReturnsCopy()
        {
            var cache = new BotPlayerCache(new BotCacheSettings());
            cache.PutLoadedUser(User(), cache.Version(1));

            Assert.True(cache.TryGetUser(1, out var first));
            first.FirstName = "Изменён";

            Assert.True(cache.TryGetUser(1, out var second));
            Assert.Equal("Вася", second.FirstName);

            Assert.True(cache.TryGetUserId(EMessenger.Vk, "77", out var id));
            Assert.Equal(1L, id);
            Assert.False(cache.TryGetUserId(EMessenger.Telegram, "77", out _));
        }

        [Fact]
        public void StaleLoad_IsNotCached()
        {
            var cache = new BotPlayerCache(new BotCacheSettings());

            var version = cache.Version(1);
            cache.Clean(1); // пока шёл запрос в БД, данные поменялись
            cache.PutLoadedUser(User(), version);

            Assert.False(cache.TryGetUser(1, out _));
        }

        [Fact]
        public void Clean_RemovesEverythingOfPlayer()
        {
            var cache = new BotPlayerCache(new BotCacheSettings());
            cache.PutLoadedUser(User(), 0);
            cache.PutLoadedSubscription(1, null, 0);
            cache.PutLoadedSaveJson(1, "{}", 0);

            cache.Clean(1);

            Assert.False(cache.TryGetUser(1, out _));
            Assert.False(cache.TryGetUserId(EMessenger.Vk, "77", out _));
            Assert.False(cache.TryGetSubscription(1, out _));
            Assert.False(cache.TryGetSaveJson(1, out _));
        }

        [Fact]
        public void CleanSubscription_KeepsUser()
        {
            var cache = new BotPlayerCache(new BotCacheSettings());
            cache.PutLoadedUser(User(), 0);
            cache.PutLoadedSubscription(1, null, 0);

            cache.CleanSubscription(1);

            Assert.True(cache.TryGetUser(1, out _));
            Assert.False(cache.TryGetSubscription(1, out _));
        }

        [Fact]
        public void Subscription_AbsenceIsCachedToo()
        {
            var cache = new BotPlayerCache(new BotCacheSettings());
            Assert.False(cache.TryGetSubscription(1, out _));

            cache.PutLoadedSubscription(1, null, 0);

            Assert.True(cache.TryGetSubscription(1, out var sub));
            Assert.Null(sub);
        }

        [Fact]
        public void Subscription_ExpiredInCache_GivesNoAccess()
        {
            var cache = new BotPlayerCache(new BotCacheSettings());

            cache.PutLoadedSubscription(1, new SubscriptionModel { BotUserId = 1, PaidUntil = DateTime.UtcNow.AddDays(1) }, 0);
            cache.PutLoadedSubscription(2, new SubscriptionModel { BotUserId = 2, PaidUntil = DateTime.UtcNow.AddSeconds(-1) }, 0);

            Assert.True(cache.TryGetSubscription(1, out var alive));
            Assert.NotNull(alive);
            Assert.True(cache.TryGetSubscription(2, out var expired));
            Assert.Null(expired);
        }

        [Fact]
        public void Disabled_OrZeroLifetime_ReturnsNothing()
        {
            var off = new BotPlayerCache(new BotCacheSettings { Enabled = false });
            off.PutLoadedUser(User(), 0);
            Assert.False(off.TryGetUser(1, out _));

            var zero = new BotPlayerCache(new BotCacheSettings { PlayerSeconds = 0 });
            zero.PutLoadedUser(User(), 0);
            Assert.False(zero.TryGetUser(1, out _));
        }
    }
}
