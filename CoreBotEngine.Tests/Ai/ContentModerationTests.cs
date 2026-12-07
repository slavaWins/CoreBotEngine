using CoreBotEngine.Ai;
using System.Net;

namespace CoreBotEngine.Tests
{
    public class ContentModerationTests
    {
        private static ContentModerationService Service(FakeHttp http, ModerationSettings? settings = null) =>
            new(new AiModelService(http, new AiSettings { ApiKey = "test" }), settings ?? new ModerationSettings());

        /// <summary> Только локальный стоп-лист </summary>
        private static ContentModerationService Local(params string[] extraWords) =>
            Service(FakeHttp.Broken(), new ModerationSettings { UseAi = false, ExtraBannedWords = extraWords.ToList() });

        private static FakeHttp Verdict(string json) => new(_ => AiModelServiceTests.Completion(json));

        #region Стоп-лист

        [Theory]
        [InlineData("сука")]
        [InlineData("суууука")]
        [InlineData("cyka")]        // латиницей
        [InlineData("б л я д ь")]
        [InlineData("б.л.я.д.ь")]
        [InlineData("FuuuCk")]
        public async Task Profanity_Denied(string text)
        {
            var r = await Local().CheckAsync(text);

            Assert.False(r.IsAllowed);
            Assert.Equal("profanity", r.Category);
            Assert.Equal("local", r.Source);
            Assert.Equal("🚫 Не прошло модерацию: нецензурная лексика.", r.UserMessage);
        }

        [Theory]
        [InlineData("Я колебался")]
        [InlineData("три рубля")]
        [InlineData("Книга про Нигерию")]
        [InlineData("Барсук 2000")]
        [InlineData("")]
        public async Task NormalText_Allowed(string text)
        {
            var r = await Local().CheckAsync(text);
            Assert.True(r.IsAllowed);
            Assert.Equal("", r.UserMessage);
        }

        [Theory]
        [InlineData("Админ", EModerationKind.PublicName)]
        [InlineData("Вася Поддержка", EModerationKind.PublicName)]
        [InlineData("admin", EModerationKind.Login)]
        [InlineData("support", EModerationKind.Login)]
        public async Task ReservedNames_Denied(string text, EModerationKind kind) =>
            Assert.Equal("impersonation", (await Local().CheckAsync(text, kind)).Category);

        [Fact]
        public async Task ReservedNames_AllowedInPlainText() =>
            Assert.True(await Local().IsAllowedAsync("Админ, привет"));

        [Theory]
        [InlineData("заходи t.me/channel")]
        [InlineData("http://example.org")]
        [InlineData("пиши @vasya")]
        public async Task Links_Denied(string text) => Assert.Equal("spam", (await Local().CheckAsync(text)).Category);

        [Fact]
        public async Task ExtraBannedWords_Denied()
        {
            Assert.False(await Local("Казино").IsAllowedAsync("моё к.а.з.и.н.о 777"));
            Assert.True(await Local().IsAllowedAsync("моё казино 777"));
        }

        #endregion

        [Fact]
        public async Task Disabled_AllowsEverything()
        {
            var r = await Service(FakeHttp.Broken(), new ModerationSettings { Enabled = false }).CheckAsync("сука");
            Assert.True(r.IsAllowed);
            Assert.Equal("off", r.Source);
        }

        #region AI

        [Fact]
        public async Task LocalDeny_DoesNotCallAi()
        {
            var http = Verdict("""{ "Allowed": true }""");
            Assert.False(await Service(http).IsAllowedAsync("сука"));
            Assert.Empty(http.Calls);
        }

        [Fact]
        public async Task AiDeny_WithoutReason_UsesDefaultReason()
        {
            var r = await Service(Verdict("""{ "Allowed": false, "Category": "Politics", "Reason": "" }""")).CheckAsync("текст");

            Assert.False(r.IsAllowed);
            Assert.Equal("ai", r.Source);
            Assert.Equal("politics", r.Category);
            Assert.Equal("политика запрещена", r.Reason);
        }

        [Fact]
        public async Task AiResult_IsCached_PerKind()
        {
            var http = Verdict("""{ "Allowed": true, "Category": "ok" }""");
            var service = Service(http);

            await service.CheckAsync("Барсик");
            await service.CheckAsync(" барсик ");
            Assert.Single(http.Calls);

            await service.CheckAsync("Барсик", EModerationKind.PublicName);
            Assert.Equal(2, http.Calls.Count);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task AiFailed_DependsOnSettings_AndIsNotCached(bool allowWhenFails)
        {
            var http = new FakeHttp(_ => "{}", HttpStatusCode.InternalServerError);
            var service = Service(http, new ModerationSettings { AllowWhenAiFails = allowWhenFails });

            var r = await service.CheckAsync("Барсик");
            Assert.Equal(allowWhenFails, r.IsAllowed);
            Assert.False(r.IsChecked);

            await service.CheckAsync("Барсик");
            Assert.Equal(2, http.Calls.Count);
        }

        #endregion
    }
}
