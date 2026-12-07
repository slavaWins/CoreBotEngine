using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Tests
{
    public class BotResponseTests
    {
        [Fact]
        public void AddButton_IsClicked_OnlyForPressedAction()
        {
            var response = new BotResponse(new BotRequest { Action = "shop" });

            Assert.True(response.AddButton("Магазин", "shop").Is);
            Assert.False(response.AddButton("Назад", "back").Is);
        }

        [Fact]
        public void AddButton_WithoutAction_UsesText()
        {
            var response = new BotResponse(new BotRequest { Action = "Назад" });

            Assert.True(response.AddButton("Назад").Is);
            Assert.Equal("Назад", response.Rows[0][0].Command);
        }

        [Fact]
        public void AddButton_WrapsAfterThreeInRow()
        {
            var response = new BotResponse();
            for (var i = 1; i <= 4; i++) response.AddButton("b" + i);

            Assert.Equal(new[] { 3, 1 }, response.Rows.Select(r => r.Count).ToArray());
            Assert.Equal(4, response.ButtonsCount);
        }

        [Fact]
        public void AddButton_WrapsByTextLength()
        {
            var response = new BotResponse();
            response.AddButton(new string('a', 20));
            response.AddButton(new string('b', 14)); // ровно 34 — ещё влезает
            response.AddButton("c");

            Assert.Equal(new[] { 2, 1 }, response.Rows.Select(r => r.Count).ToArray());
        }

        [Fact]
        public void AddLine_DoesNotCreateExtraRows_AndEmptyRowsAreNotSent()
        {
            var response = new BotResponse();
            response.AddLine();
            Assert.Empty(response.Rows);

            response.AddButton("a");
            response.AddLine().AddLine();
            response.AddButton("b");
            response.AddLine();

            var rows = response.ToOutgoing().Keyboard!.Rows;
            Assert.Equal(new[] { 1, 1 }, rows.Select(r => r.Count).ToArray());
        }

        [Fact]
        public void AddText_JoinsLines() =>
            Assert.Equal("раз\nдва", new BotResponse().AddText("раз").AddText("два").Text);

        [Fact]
        public void AddImage_MissingFileSkipped_UrlAdded()
        {
            var response = new BotResponse();
            response.AddImage("Images/" + Guid.NewGuid() + ".jpg");
            Assert.Empty(response.Media);

            response.AddImage("https://site.ru/a.jpg");
            var media = Assert.Single(response.Media);
            Assert.Equal(EBotMediaType.Image, media.Type);
            Assert.True(media.IsUrl);
        }

        [Fact]
        public void Alert_ReplacesEverything()
        {
            var response = new BotResponse().AddText("старое").AsNotify();
            response.AddButton("старая");

            response.Alert("Ошибка", "Понятно", "ok");

            Assert.Equal("Ошибка", response.Text);
            Assert.Null(response.NotifySlot);
            Assert.Equal("ok", Assert.Single(Assert.Single(response.Rows)).Command);
        }

        [Fact]
        public void KeyboardMap_RoundTrip_FirstDuplicateWins()
        {
            var response = new BotResponse();
            response.AddButton("Играть", "play");
            response.AddButton("Играть", "other");
            response.AddButton("🏠 На главную", "home");

            var map = BotResponse.ParseKeyboardMap(response.BuildKeyboardMapJson());

            Assert.Equal(2, map.Count);
            Assert.Equal("play", map["Играть"]);
            Assert.Equal("home", map["🏠 На главную"]);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("{битый json")]
        public void ParseKeyboardMap_Bad_IsEmpty(string? json) => Assert.Empty(BotResponse.ParseKeyboardMap(json));

        public class SampleData
        {
            public int Level { get; set; }
            public string? Name { get; set; }
        }

        [Fact]
        public void RoomData_RoundTrip()
        {
            object data = new SampleData { Level = 3, Name = "Вася" };
            var back = RoomData.Deserialize<SampleData>(RoomData.Serialize(data));

            Assert.NotNull(back);
            Assert.Equal(3, back.Level);
            Assert.Equal("Вася", back.Name);
        }

        [Fact]
        public void RoomData_Bad_IsNull()
        {
            Assert.Null(RoomData.Deserialize<SampleData>(null));
            Assert.Null(RoomData.Deserialize<SampleData>("{битый"));
        }
    }
}
