using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;
using CoreBotEngine.Payments;

namespace CoreBotEngine.Tests
{
    /// <summary> Без уведомлений юзеру (notifyUser: false) — для них нужен весь движок </summary>
    public class PaymentServiceTests
    {
        private static readonly TariffConfig Vip = new() { Key = "vip", Title = "VIP", Price = 199, Days = 30, Plan = ESubscriptionPlan.Plan1 };

        private readonly TestDb _db = new();
        private readonly FakePollingProvider _provider = new();
        private readonly BotUserModel _user = new() { Id = 1, Messenger = EMessenger.Telegram };

        /// <summary> Каждый вызов — как новый scope: свои репозитории и контексты </summary>
        private PaymentService Service()
        {
            var providers = new IPaymentProvider[] { _provider };
            var scopes = new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

            return new PaymentService(
                new PaymentRepository(_db),
                new SubscriptionService(new SubscriptionRepository(_db), providers, _db.NoCache),
                providers,
                new TariffCatalog(new BotEngineSettings { Tariffs = new() { Vip } }),
                new BotNotifier(scopes));
        }

        private async Task<long> StartAsync() => (await Service().StartAsync(_user, Vip, _provider)).PaymentId;

        private async Task<PaymentModel> PaymentAsync() => Assert.Single(await _db.AllAsync<PaymentModel>());

        private Task<List<SubscriptionModel>> SubsAsync() => _db.AllAsync<SubscriptionModel>();

        [Fact]
        public void ProvidersFor_EnabledAndSupported()
        {
            Assert.Single(Service().ProvidersFor(EMessenger.Telegram));
            Assert.Empty(Service().ProvidersFor(EMessenger.Vk));

            _provider.IsEnabled = false;
            Assert.Empty(Service().ProvidersFor(EMessenger.Telegram));
        }

        [Fact]
        public async Task Start_SavesPendingPayment()
        {
            var result = await Service().StartAsync(_user, Vip, _provider);

            Assert.True(result.IsSuccess);
            Assert.Equal("https://pay.example/1", result.Url);

            var payment = await PaymentAsync();
            Assert.Equal(result.PaymentId, payment.Id);
            Assert.Equal(EPaymentStatus.Pending, payment.Status);
            Assert.Equal(199m, payment.Amount);
            Assert.Equal("ext-" + payment.Id, payment.ProviderPaymentId);
            Assert.Empty(await SubsAsync());
        }

        [Fact]
        public async Task Start_ProviderFailed_MarksFailed()
        {
            _provider.ThrowOnCreate = true;
            var result = await Service().StartAsync(_user, Vip, _provider);

            Assert.False(result.IsSuccess);
            Assert.Equal(EPaymentStatus.Failed, (await PaymentAsync()).Status);
        }

        /// <summary> Повторный вебхук / двойное нажатие не должны продлить подписку дважды </summary>
        [Fact]
        public async Task Confirm_Twice_GivesSubscriptionOnce()
        {
            var id = await StartAsync();

            var first = await Service().ConfirmAsync(id, notifyUser: false);
            var second = await Service().ConfirmAsync(id, notifyUser: false);

            Assert.NotNull(first);
            Assert.NotNull(second);
            Assert.Equal(first.PaidUntil, second.PaidUntil);

            Assert.Equal(first.PaidUntil, Assert.Single(await SubsAsync()).PaidUntil);

            var payment = await PaymentAsync();
            Assert.Equal(EPaymentStatus.Succeeded, payment.Status);
            Assert.NotNull(payment.PaidAt);
        }

        [Fact]
        public async Task Confirm_UnknownPayment_IsNull() => Assert.Null(await Service().ConfirmAsync(12345, notifyUser: false));

        [Theory]
        [InlineData(EPaymentStatus.Pending, 0)]
        [InlineData(EPaymentStatus.Succeeded, 1)]
        [InlineData(EPaymentStatus.Failed, 0)]
        [InlineData(EPaymentStatus.Canceled, 0)]
        public async Task Check_AppliesProviderStatus(EPaymentStatus status, int subscriptions)
        {
            var id = await StartAsync();
            _provider.CheckResult = status;

            Assert.Equal(status, await Service().CheckAsync(id));
            Assert.Equal(status, (await PaymentAsync()).Status);
            Assert.Equal(subscriptions, (await SubsAsync()).Count);
        }

        [Fact]
        public async Task Cancel_NotPaid_Canceled()
        {
            var id = await StartAsync();

            Assert.Equal(EPaymentStatus.Canceled, await Service().CancelPaymentAsync(id));
            Assert.Equal(EPaymentStatus.Canceled, (await PaymentAsync()).Status);
        }

        [Fact]
        public async Task Cancel_AlreadyPaid_GivesSubscription()
        {
            var id = await StartAsync();
            _provider.CancelResult = EPaymentStatus.Succeeded;

            Assert.Equal(EPaymentStatus.Succeeded, await Service().CancelPaymentAsync(id));
            Assert.Equal(EPaymentStatus.Succeeded, (await PaymentAsync()).Status);
            Assert.Single(await SubsAsync());
        }

        /// <summary> Банк не ответил: юзеру — "отменено", но платёж остаётся Pending, чтобы не потерять деньги </summary>
        [Fact]
        public async Task Cancel_BankUnavailable_KeepsPolling()
        {
            var id = await StartAsync();
            _provider.ThrowOnCancel = true;

            Assert.Equal(EPaymentStatus.Canceled, await Service().CancelPaymentAsync(id));
            Assert.Equal(EPaymentStatus.Pending, (await PaymentAsync()).Status);
        }

        [Fact]
        public async Task FailPayment_DoesNotTouchPaid()
        {
            var id = await StartAsync();
            await Service().ConfirmAsync(id, notifyUser: false);

            await Service().FailPaymentAsync(id);

            Assert.Equal(EPaymentStatus.Succeeded, (await PaymentAsync()).Status);
        }
    }
}
