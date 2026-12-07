using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;
using CoreBotEngine.Payments;
using CoreBotEngine.Payments.VkDonut;

namespace CoreBotEngine.Tests
{
    public class VkDonutTests
    {
        private static readonly TariffConfig Premium = new() { Key = "premium", Title = "Premium", Price = 199, Days = 30, Plan = ESubscriptionPlan.Plan1 };
        private static readonly TariffConfig Vip = new() { Key = "vip", Title = "VIP", Price = 499, Days = 30, Plan = ESubscriptionPlan.Plan2 };

        private readonly TestDb _db = new();
        private readonly FakeRenewalProvider _provider = new();

        private SubscriptionService Subscriptions() => new(new SubscriptionRepository(_db), new IPaymentProvider[] { _provider }, _db.NoCache);

        private PaymentService Payments()
        {
            var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();
            return new PaymentService(new PaymentRepository(_db), Subscriptions(), new IPaymentProvider[] { _provider },
                new TariffCatalog(new BotEngineSettings { Tariffs = new() { Premium, Vip } }), new BotNotifier(scopes));
        }

        private Task<SubscriptionModel> AddSub(double daysLeft) => _db.AddAsync(new SubscriptionModel
        {
            BotUserId = 1,
            TariffKey = "premium",
            PaidUntil = DateTime.UtcNow.AddDays(daysLeft),
            ProviderKey = _provider.Key,
            AutoRenew = true,
        });

        [Fact]
        public void Parse_Create()
        {
            var ev = VkDonutEvent.Parse("""
                {"group_id":1,"type":"donut_subscription_create","event_id":"abc","object":{"amount":199,"amount_without_fee":179.1,"user_id":42}}
                """);

            Assert.NotNull(ev);
            Assert.Equal(VkDonutEventTypes.Create, ev.Type);
            Assert.Equal("abc", ev.EventId);
            Assert.Equal(42, ev.UserId);
            Assert.Equal(199m, ev.Amount);
        }

        [Fact]
        public void Parse_UnknownEvent_AndGarbage()
        {
            var ev = VkDonutEvent.Parse("""{"type":"something_new","object":{"from_id":7,"amount":50.5}}""");
            Assert.NotNull(ev);
            Assert.Equal(7, ev.UserId);
            Assert.Equal(50.5m, ev.Amount);
            Assert.NotEmpty(ev.EventId);

            Assert.Null(VkDonutEvent.Parse("не json"));
            Assert.Null(VkDonutEvent.Parse("{}"));
            Assert.Null(VkDonutEvent.Parse(null));
        }

        [Theory]
        [InlineData(50, null)]
        [InlineData(199, "premium")]
        [InlineData(498, "premium")]
        [InlineData(1000, "vip")]
        public void PickTariff_MostExpensiveAffordable(int amount, string? expected)
            => Assert.Equal(expected, VkDonutService.PickTariff(new[] { Premium, Vip }, amount)?.Key);

        [Fact]
        public void OneTime_HiddenUntilEventTypeKnown()
        {
            var s = new VkDonutSettings { Enabled = true };
            s.OneTime.PostUrl = "https://vk.com/wall-1_2";
            Assert.False(s.IsOneTimeActive);

            s.OneTime.EventTypes.Add("some_event");
            Assert.True(s.IsOneTimeActive);
        }

        /// <summary> Реальное событие: id и суммы приходят дробными </summary>
        [Fact]
        public void Parse_PriceChanged_FloatUserId()
        {
            var ev = VkDonutEvent.Parse("""
                {"group_id":1,"type":"donut_subscription_price_changed","event_id":"e","v":"5.199","object":{"amount_old":150.0,"amount_new":144.0,"user_id":44848018.0}}
                """);

            Assert.NotNull(ev);
            Assert.Equal(44848018, ev.UserId);
            Assert.Equal(150m, ev.AmountOld);
            Assert.Equal(144m, ev.AmountNew);
        }

        [Fact]
        public void TopTariff_MaxPlanAmongMonthly()
        {
            var year = new TariffConfig { Key = "year", Price = 1990, Days = 365, Plan = ESubscriptionPlan.Plan3 };

            Assert.Same(Vip, VkDonutRegularProvider.TopTariff(new[] { Vip, Premium, year }));
            Assert.Null(VkDonutRegularProvider.TopTariff(new[] { year }));
        }

        [Fact]
        public void Regular_OnlyMonthlyTariffs()
        {
            Assert.True(VkDonutRegularProvider.IsMonthlyTariff(Premium));
            Assert.False(VkDonutRegularProvider.IsMonthlyTariff(new TariffConfig { Key = "year", Price = 1990, Days = 365 }));
            Assert.False(VkDonutRegularProvider.IsMonthlyTariff(new TariffConfig { Key = "stars", Price = 199, Days = 30, Currency = "XTR" }));
        }

        /// <summary> Выбрал в боте Premium, а в ВК оформил уровень VIP — закрываем тот же платёж, но с VIP. Повтор события не засчитываем </summary>
        [Fact]
        public async Task AcceptExternal_ClosesPending_Once()
        {
            await Payments().StartAsync(new BotUserModel { Id = 1, Messenger = EMessenger.Vk }, Premium, _provider);

            var service = Payments();
            var pending = await service.FindPendingAsync(1, _provider.Key);
            Assert.NotNull(pending);

            Assert.True(await service.AcceptExternalAsync(1, Vip, 499, _provider.Key, "ev1", pending, notifyUser: false));
            Assert.False(await Payments().AcceptExternalAsync(1, Vip, 499, _provider.Key, "ev1", notifyUser: false));

            var payment = Assert.Single(await _db.AllAsync<PaymentModel>());
            Assert.Equal(EPaymentStatus.Succeeded, payment.Status);
            Assert.Equal("vip", payment.TariffKey);

            var sub = Assert.Single(await _db.AllAsync<SubscriptionModel>());
            Assert.Equal("vip", sub.TariffKey);
            Assert.True(sub.AutoRenew);
        }

        /// <summary> Отменил VK Донат и вернул: подписка снова активна, оплаченный срок прежний </summary>
        [Fact]
        public async Task ActivateFromProvider_AfterCancel_KeepsPaidUntil()
        {
            var before = await AddSub(daysLeft: 20);
            await Subscriptions().CanceledAtProviderAsync(1, _provider.Key);
            await Subscriptions().ActivateFromProviderAsync(1, Premium, _provider.Key);

            var sub = Assert.Single(await _db.AllAsync<SubscriptionModel>());
            Assert.Equal(ESubscriptionStatus.Active, sub.Status);
            Assert.True(sub.AutoRenew);
            Assert.Null(sub.CanceledAt);
            Assert.Equal(before.PaidUntil, sub.PaidUntil);
        }

        [Fact]
        public async Task ActivateFromProvider_NoSubscription_GivesTariffDays()
        {
            await Subscriptions().ActivateFromProviderAsync(1, Premium, _provider.Key);

            var sub = Assert.Single(await _db.AllAsync<SubscriptionModel>());
            Assert.Equal(DateTime.UtcNow.AddDays(30), sub.PaidUntil, TimeSpan.FromMinutes(1));
        }

        /// <summary> Тот же тариф был оплачен другой платёжкой — дальше его продлевает VK Донат, срок не теряется </summary>
        [Fact]
        public async Task ActivateFromProvider_TakesOverSameTariff()
        {
            await AddSub(daysLeft: 20);
            await Subscriptions().ActivateFromProviderAsync(1, Premium, "other");

            Assert.Equal("other", Assert.Single(await _db.AllAsync<SubscriptionModel>()).ProviderKey);
        }

        [Fact]
        public async Task CanceledAtProvider_KeepsAccess_AndIgnoresOtherProvider()
        {
            await AddSub(daysLeft: 10);

            Assert.Null(await Subscriptions().CanceledAtProviderAsync(1, "other"));
            Assert.NotNull(await Subscriptions().CanceledAtProviderAsync(1, _provider.Key));

            Assert.Equal(ESubscriptionStatus.Canceled, Assert.Single(await _db.AllAsync<SubscriptionModel>()).Status);
            Assert.NotNull(await Subscriptions().GetActiveAsync(1));
        }

        /// <summary> Срок вышел, события о продлении нет: день ждём с доступом, потом закрываем </summary>
        [Fact]
        public async Task ExpireOutdated_WaitsForRenewalOnce()
        {
            await AddSub(daysLeft: -1);

            Assert.Empty(await Subscriptions().ExpireOutdatedAsync());
            Assert.NotNull(await Subscriptions().GetActiveAsync(1));

            await using (var db = _db.CreateDbContext())
            {
                (await db.bot_subscriptions.SingleAsync()).PaidUntil = DateTime.UtcNow.AddMinutes(-1);
                await db.SaveChangesAsync();
            }

            Assert.Single(await Subscriptions().ExpireOutdatedAsync());
            Assert.Null(await Subscriptions().GetActiveAsync(1));
        }

        private class FakeRenewalProvider : IPaymentProvider
        {
            public TimeSpan RenewalGrace => TimeSpan.FromDays(1);

            public string Key => "fake_donut";
            public string Title => "Fake";
            public bool IsEnabled => true;
            public bool SupportsRecurring => true;
            public bool IsSupported(EMessenger messenger) => messenger == EMessenger.Vk;

            public Task<PaymentStartResult> CreatePaymentAsync(PaymentModel payment, BotUserModel user, TariffConfig tariff, CancellationToken ct = default)
                => Task.FromResult(new PaymentStartResult { Url = "https://vk.com/donut/club1" });

            public Task<EPaymentStatus> CheckPaymentAsync(PaymentModel payment, CancellationToken ct = default) => Task.FromResult(payment.Status);
            public Task CancelSubscriptionAsync(SubscriptionModel subscription, CancellationToken ct = default) => Task.CompletedTask;
        }
    }
}
