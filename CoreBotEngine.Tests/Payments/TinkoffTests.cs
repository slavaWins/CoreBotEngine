using CoreBotEngine.Data.Models;
using CoreBotEngine.Payments;
using CoreBotEngine.Payments.Tinkoff;
using System.Text.Json.Nodes;

namespace CoreBotEngine.Tests
{
    public class TinkoffTests
    {
        private static TinkoffSettings Settings() => new()
        {
            Enabled = true,
            Demo = new TinkoffTerminal { TerminalKey = "MerchantTerminalKey", Password = "usaf8fw8fsw21g" },
        };

        private static TinkoffPaymentProvider Provider(FakeHttp http, TinkoffSettings? settings = null)
        {
            settings ??= Settings();
            return new TinkoffPaymentProvider(settings, new TinkoffClient(http, settings));
        }

        private static string State(string status) =>
            $$"""{ "Success": true, "ErrorCode": "0", "Status": "{{status}}", "PaymentId": "123", "PaymentURL": "https://pay.example/123" }""";

        private const string Error = """{ "Success": false, "ErrorCode": "7", "Message": "Ошибка" }""";

        private static PaymentModel Payment() => new() { Id = 5, Amount = 199.90m, Currency = "RUB", Days = 30, ProviderPaymentId = "123" };

        #region Подпись и настройки

        /// <summary> Пример подписи из документации Т-Банка </summary>
        [Fact]
        public void MakeToken_MatchesBankDocs()
        {
            var settings = Settings();
            var client = new TinkoffClient(new FakeHttp(_ => "{}"), settings);

            var token = client.MakeToken(new Dictionary<string, object?>
            {
                ["TerminalKey"] = "MerchantTerminalKey",
                ["Amount"] = 19200L,
                ["OrderId"] = "21090",
                ["Description"] = "Подарочная карта на 1000 рублей",
                // ниже — то, что в подписи участвовать не должно
                ["DATA"] = new Dictionary<string, string> { ["Phone"] = "+71234567890" },
                ["Token"] = "старый",
                ["SuccessURL"] = null,
            });

            Assert.Equal("0024a00af7c350a3a67ca168ce06502aa72772456662e38696d48b56ee9c97d9", token);
        }

        [Fact]
        public void Settings_ModeSelectsTerminal()
        {
            var s = Settings();
            Assert.True(s.IsDemo);
            Assert.True(s.IsConfigured);

            s.Mode = " PROD ";
            Assert.False(s.IsDemo);
            Assert.Same(s.Prod, s.Terminal);
            Assert.False(s.IsConfigured); // боевых ключей нет
        }

        #endregion

        [Theory]
        [InlineData("CONFIRMED", EPaymentStatus.Succeeded)]
        [InlineData("CANCELED", EPaymentStatus.Canceled)]
        [InlineData("DEADLINE_EXPIRED", EPaymentStatus.Canceled)]
        [InlineData("REJECTED", EPaymentStatus.Failed)]
        [InlineData("REFUNDED", EPaymentStatus.Failed)]
        [InlineData("NEW", EPaymentStatus.Pending)]
        [InlineData("AUTHORIZED", EPaymentStatus.Pending)]
        [InlineData("", EPaymentStatus.Pending)]
        public void Map_Status(string bank, EPaymentStatus expected) => Assert.Equal(expected, TinkoffPaymentProvider.Map(bank));

        #region Создание

        [Fact]
        public async Task Create_SendsKopecks_ReturnsUrl()
        {
            var http = new FakeHttp(_ => State("NEW"));

            var result = await Provider(http).CreatePaymentAsync(Payment(), new BotUserModel { Id = 1 }, new TariffConfig { Key = "vip", Title = "VIP" });

            Assert.Equal("https://pay.example/123", result.Url);
            Assert.Equal("123", result.ProviderPaymentId);

            var call = Assert.Single(http.Calls);
            Assert.Equal("Init", call.Method);

            var body = JsonNode.Parse(call.Body)!;
            Assert.Equal(19990L, body["Amount"]!.GetValue<long>());
            Assert.StartsWith("bot5-", body["OrderId"]!.GetValue<string>());
            Assert.Null(body["SuccessURL"]);
            Assert.Null(body["Receipt"]);
        }

        [Fact]
        public async Task Create_NotRub_ThrowsWithoutRequest()
        {
            var http = new FakeHttp(_ => State("NEW"));
            var payment = Payment();
            payment.Currency = "USD";

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Provider(http).CreatePaymentAsync(payment, new BotUserModel(), new TariffConfig()));

            Assert.Empty(http.Calls);
        }

        [Fact]
        public async Task Create_BankError_Throws() =>
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                Provider(new FakeHttp(_ => Error)).CreatePaymentAsync(Payment(), new BotUserModel(), new TariffConfig()));

        #endregion

        #region Проверка и отмена

        [Fact]
        public async Task Check_Authorized_IsConfirmed()
        {
            var http = new FakeHttp(method => State(method == "Confirm" ? "CONFIRMED" : "AUTHORIZED"));

            Assert.Equal(EPaymentStatus.Succeeded, await Provider(http).CheckPaymentAsync(Payment()));
            Assert.Equal(new[] { "GetState", "Confirm" }, http.Methods.ToArray());
        }

        [Fact]
        public async Task Check_NoNetworkOrBankError_StaysPending()
        {
            Assert.Equal(EPaymentStatus.Pending, await Provider(FakeHttp.Broken()).CheckPaymentAsync(Payment()));
            Assert.Equal(EPaymentStatus.Pending, await Provider(new FakeHttp(_ => Error)).CheckPaymentAsync(Payment()));
            Assert.Equal(EPaymentStatus.Pending, await Provider(new FakeHttp(_ => "<html>502</html>")).CheckPaymentAsync(Payment()));
        }

        /// <summary> Cancel по оплаченному платежу у банка — это возврат денег </summary>
        [Fact]
        public async Task Cancel_AlreadyPaid_DoesNotRefund()
        {
            var http = new FakeHttp(_ => State("CONFIRMED"));

            Assert.Equal(EPaymentStatus.Succeeded, await Provider(http).CancelAtProviderAsync(Payment()));
            Assert.DoesNotContain("Cancel", http.Methods);
        }

        [Fact]
        public async Task Cancel_NotPaid_CancelsInBank()
        {
            var http = new FakeHttp(method => State(method == "Cancel" ? "CANCELED" : "NEW"));

            Assert.Equal(EPaymentStatus.Canceled, await Provider(http).CancelAtProviderAsync(Payment()));
            Assert.Equal(new[] { "GetState", "Cancel" }, http.Methods.ToArray());
        }

        [Fact]
        public async Task Cancel_BankRefused_StaysPending()
        {
            var http = new FakeHttp(method => method == "Cancel" ? Error : State("NEW"));
            Assert.Equal(EPaymentStatus.Pending, await Provider(http).CancelAtProviderAsync(Payment()));
        }

        #endregion
    }
}
