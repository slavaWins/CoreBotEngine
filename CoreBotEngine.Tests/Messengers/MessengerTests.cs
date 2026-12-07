using CoreBotEngine.Messengers;
using CoreBotEngine.Messengers.Telegram;
using CoreBotEngine.Messengers.Vk;
using System.Text.Json.Nodes;

namespace CoreBotEngine.Tests
{
    public class MessengerTests
    {
        private static BotKeyboard Keyboard(string command) =>
            new() { Rows = new() { new() { new BotButton("Кнопка", command) } } };

        [Fact]
        public void Cut_LimitsLength()
        {
            var max = new string('a', MessengerTextHelper.MaxTextLength);

            Assert.Equal("…", MessengerTextHelper.Cut(null));
            Assert.Equal("…", MessengerTextHelper.Cut("  "));
            Assert.Equal(max, MessengerTextHelper.Cut(max));
            Assert.Equal(max + "…", MessengerTextHelper.Cut(max + "b"));
        }

        [Fact]
        public void CutChars_LimitsLength()
        {
            Assert.Equal("абв", MessengerTextHelper.CutChars("абвгд", 3));
            Assert.Equal("аб", MessengerTextHelper.CutChars("аб", 3));
        }

        [Fact]
        public void Keyboard_IsEmpty()
        {
            Assert.True(new BotKeyboard().IsEmpty);
            Assert.True(new BotKeyboard { Rows = new() { new() } }.IsEmpty);
            Assert.False(Keyboard("a").IsEmpty);
        }

        [Fact]
        public void CanBeInline_LimitIs64Bytes_NotChars()
        {
            Assert.True(TelegramClient.CanBeInline(Keyboard(new string('a', 64))));
            Assert.False(TelegramClient.CanBeInline(Keyboard(new string('a', 65))));
            Assert.True(TelegramClient.CanBeInline(Keyboard(new string('я', 32))));
            Assert.False(TelegramClient.CanBeInline(Keyboard(new string('я', 33))));
            Assert.False(TelegramClient.CanBeInline(Keyboard("")));
        }

        [Fact]
        public void Vk_InlineKeyboard_JsonAndLimits()
        {
            var node = JsonNode.Parse(VkClient.BuildInlineJson(Keyboard("refresh"), callback: true))!;
            var action = node["buttons"]![0]![0]!["action"];

            Assert.Equal("true", node["inline"].Str());
            Assert.Equal("callback", action!["type"].Str());
            Assert.Equal("{\"inline\":\"refresh\"}", action["payload"].Str());

            var row = Enumerable.Range(0, 5).Select(i => new BotButton("b" + i, "a" + i)).ToList();
            Assert.True(VkClient.CanBeInline(new BotKeyboard { Rows = new() { row, row } }));
            Assert.False(VkClient.CanBeInline(new BotKeyboard { Rows = new() { row, row, row } }));
        }

        [Fact]
        public void Vk_DonutUrl()
        {
            Assert.Equal("https://vk.ru/mygroup?w=donut_payment-123", VkClient.BuildDonutUrl("mygroup", 123));
            Assert.Equal("https://vk.ru/club123?w=donut_payment-123", VkClient.BuildDonutUrl(null, 123));
        }

        [Fact]
        public void Vk_MapCallback()
        {
            var msg = VkClient.MapCallback("""
                {"type":"message_event","object":{"user_id":42,"peer_id":42,"event_id":"e1","payload":{"inline":"refresh"}}}
                """);

            Assert.NotNull(msg);
            Assert.Equal("refresh", msg.Command);
            Assert.Equal("42", msg.UserId);
            Assert.Equal("e1", msg.CallbackId);
            Assert.True(msg.IsInlineButton);
            Assert.False(msg.IsGroupChat);

            Assert.Null(VkClient.MapCallback("""{"type":"message_event","object":{"user_id":42,"peer_id":42}}"""));
        }

        [Fact]
        public void Hub_FindsClient_OrThrows()
        {
            var tg = new FakeMessengerClient { Messenger = EMessenger.Telegram };
            var hub = new MessengerHub(new IMessengerClient[] { tg });

            Assert.Same(tg, hub.Get(EMessenger.Telegram));
            Assert.Throws<InvalidOperationException>(() => hub.Get(EMessenger.Vk));
        }

        [Fact]
        public void JsonNode_StrAndLong()
        {
            var node = JsonNode.Parse("""{ "text": "привет", "num": 15, "numText": "42" }""")!;

            Assert.Equal("привет", node["text"].Str());
            Assert.Equal("15", node["num"].Str());
            Assert.Null(node["missing"].Str());

            Assert.Equal(15L, node["num"].Long());
            Assert.Equal(42L, node["numText"].Long());
            Assert.Equal(-1L, node["text"].Long(-1));
            Assert.Equal(0L, node["missing"].Long());
        }
    }
}
