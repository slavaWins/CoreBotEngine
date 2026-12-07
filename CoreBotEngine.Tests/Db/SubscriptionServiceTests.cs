using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Payments;

namespace CoreBotEngine.Tests
{
    public class SubscriptionServiceTests
    {
        private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(1);

        private readonly TestDb _db = new();
        private readonly FakePollingProvider _provider = new();

        private SubscriptionService Service() => new(new SubscriptionRepository(_db), new IPaymentProvider[] { _provider }, _db.NoCache);

        private static PaymentModel Payment(string tariff = "vip", int days = 30) =>
            new() { BotUserId = 1, TariffKey = tariff, Days = days, ProviderKey = "fake", ProviderPaymentId = "ext" };

        private Task<SubscriptionModel> AddSub(double daysLeft, ESubscriptionStatus status = ESubscriptionStatus.Active, string tariff = "vip", long userId = 1) =>
            _db.AddAsync(new SubscriptionModel
            {
                BotUserId = userId,
                TariffKey = tariff,
                Status = status,
                PaidUntil = DateTime.UtcNow.AddDays(daysLeft),
                ProviderKey = "fake",
                AutoRenew = true,
            });

        [Fact]
        public async Task Activate_First_CreatesFromNow()
        {
            await Service().ActivateAsync(Payment(), autoRenew: true);

            var sub = Assert.Single(await _db.AllAsync<SubscriptionModel>());
            Assert.Equal(ESubscriptionStatus.Active, sub.Status);
            Assert.Equal("vip", sub.TariffKey);
            Assert.True(sub.AutoRenew);
            Assert.Equal(DateTime.UtcNow.AddDays(30), sub.PaidUntil, Tolerance);
        }

        [Fact]
        public async Task Activate_SameTariff_ProlongsFromPaidUntil()
        {
            await AddSub(daysLeft: 10, ESubscriptionStatus.Canceled);

            await Service().ActivateAsync(Payment("VIP"), autoRenew: false);

            var sub = Assert.Single(await _db.AllAsync<SubscriptionModel>());
            Assert.Equal(ESubscriptionStatus.Active, sub.Status); // отменённая снова активна
            Assert.Null(sub.CanceledAt);
            Assert.Equal(DateTime.UtcNow.AddDays(40), sub.PaidUntil, Tolerance);
        }

        [Fact]
        public async Task Activate_OtherTariff_ClosesOldAndStartsFromNow()
        {
            var old = await AddSub(daysLeft: 10);

            await Service().ActivateAsync(Payment("pro"), autoRenew: false);

            var all = await _db.AllAsync<SubscriptionModel>();
            Assert.Equal(2, all.Count);
            Assert.Equal(ESubscriptionStatus.Expired, all.Single(x => x.Id == old.Id).Status);

            var current = all.Single(x => x.Id != old.Id);
            Assert.Equal("pro", current.TariffKey);
            Assert.Equal(DateTime.UtcNow.AddDays(30), current.PaidUntil, Tolerance);
        }

        [Fact]
        public async Task GetActive_OnlyPaidAndOwn()
        {
            await AddSub(daysLeft: -1);
            await AddSub(daysLeft: 5, ESubscriptionStatus.Expired);
            await AddSub(daysLeft: 5, userId: 2);
            Assert.Null(await Service().GetActiveAsync(1));

            await AddSub(daysLeft: 3, ESubscriptionStatus.Canceled, "canceled"); // отменена, но ещё оплачена
            Assert.Equal("canceled", (await Service().GetActiveAsync(1))?.TariffKey);
        }

        [Fact]
        public async Task Cancel_KeepsAccessUntilPaidUntil()
        {
            var before = await AddSub(daysLeft: 10);

            await Service().CancelAsync(1);

            var sub = Assert.Single(await _db.AllAsync<SubscriptionModel>());
            Assert.Equal(ESubscriptionStatus.Canceled, sub.Status);
            Assert.False(sub.AutoRenew);
            Assert.NotNull(sub.CanceledAt);
            Assert.Equal(before.PaidUntil, sub.PaidUntil);
            Assert.Equal(1, _provider.CancelSubscriptionCalls);
            Assert.NotNull(await Service().GetActiveAsync(1));
        }

        [Fact]
        public async Task Cancel_Twice_AsksProviderOnce()
        {
            await AddSub(daysLeft: 10);
            await Service().CancelAsync(1);
            await Service().CancelAsync(1);

            Assert.Equal(1, _provider.CancelSubscriptionCalls);
        }

        [Fact]
        public async Task Cancel_ProviderFailed_StillCanceled()
        {
            await AddSub(daysLeft: 10);
            _provider.ThrowOnCancel = true;

            await Service().CancelAsync(1);

            Assert.Equal(ESubscriptionStatus.Canceled, Assert.Single(await _db.AllAsync<SubscriptionModel>()).Status);
        }

        [Fact]
        public async Task ExpireOutdated_ClosesOnlyExpired()
        {
            var active = await AddSub(daysLeft: 1);
            var outdated = await AddSub(daysLeft: -1);
            await AddSub(daysLeft: -5, ESubscriptionStatus.Expired); // уже закрыта — второй раз не уведомляем

            var closed = await Service().ExpireOutdatedAsync();

            Assert.Equal(outdated.Id, Assert.Single(closed).Id);

            var all = await _db.AllAsync<SubscriptionModel>();
            Assert.Equal(ESubscriptionStatus.Active, all.Single(x => x.Id == active.Id).Status);
            Assert.Equal(ESubscriptionStatus.Expired, all.Single(x => x.Id == outdated.Id).Status);
        }
    }
}
