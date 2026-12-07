using CoreBotEngine.Ai;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CoreBotEngine.Tests
{
    public class AiModelServiceTests
    {
        /// <summary> Ответ chat completions с таким текстом модели </summary>
        public static string Completion(string content) =>
            JsonSerializer.Serialize(new { choices = new[] { new { message = new { content } } } });

        private static AiModelService Ai(FakeHttp http, string key = "test") => new(http, new AiSettings { ApiKey = key });

        [Fact]
        public async Task NoKey_FailsWithoutRequest()
        {
            var http = new FakeHttp(_ => Completion("ок"));
            var r = await Ai(http, key: "").MakeRaw("привет");

            Assert.False(r.IsSuccess);
            Assert.Empty(http.Calls);
        }

        [Fact]
        public async Task MakeRaw_ReturnsTrimmedText()
        {
            var http = new FakeHttp(_ => Completion("  Барсик \n"));
            var r = await Ai(http).MakeRaw("Имя коту", "Ты помощник");

            Assert.True(r.IsSuccess);
            Assert.Equal("Барсик", r.Value);

            var body = JsonNode.Parse(Assert.Single(http.Calls).Body)!;
            Assert.Equal(new AiSettings().Model, body["model"]!.GetValue<string>());
            Assert.Equal(2, body["messages"]!.AsArray().Count);
            Assert.Null(body["reasoning_effort"]);
        }

        [Fact]
        public async Task MakeFastRaw_UsesFastModel()
        {
            var http = new FakeHttp(_ => Completion("ок"));
            await Ai(http).MakeFastRaw("привет");

            var body = JsonNode.Parse(Assert.Single(http.Calls).Body)!;
            Assert.Equal(new AiSettings().FastModel, body["model"]!.GetValue<string>());
            Assert.Equal("minimal", body["reasoning_effort"]!.GetValue<string>());
        }

        [Fact]
        public async Task MakeWithFormat_ReadsJsonInsideMarkdown()
        {
            var http = new FakeHttp(_ => Completion("Вот ответ:\n```json\n{ \"allowed\": true, \"category\": \"ok\" }\n```"));
            var r = await Ai(http).MakeWithFormat<ModerationVerdict>("текст");

            Assert.True(r.IsSuccess);
            Assert.True(r.Value!.Allowed);
            Assert.Equal("ok", r.Value.Category);
        }

        [Fact]
        public async Task Failures_DoNotThrow()
        {
            Assert.False((await Ai(new FakeHttp(_ => "{}", HttpStatusCode.TooManyRequests)).MakeRaw("a")).IsSuccess);
            Assert.False((await Ai(FakeHttp.Broken()).MakeRaw("a")).IsSuccess);
            Assert.False((await Ai(new FakeHttp(_ => "не json")).MakeRaw("a")).IsSuccess);
            Assert.False((await Ai(new FakeHttp(_ => Completion(""))).MakeRaw("a")).IsSuccess);
            Assert.False((await Ai(new FakeHttp(_ => Completion("не json"))).MakeWithFormat<ModerationVerdict>("a")).IsSuccess);
        }

        [Fact]
        public void JsonSchema_HasPropertiesAndDescriptions()
        {
            var schema = AiJsonSchema.For<ModerationVerdict>();

            Assert.Contains("\"Allowed\"", schema);
            Assert.Contains("\"Reason\"", schema);
            Assert.Contains("текст допустим для публичного показа", schema);
        }
    }
}
