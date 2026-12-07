using CoreBotEngine.Data.Models;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Tests
{
    /// <summary> Notify-сообщения: когда правим последнее, а когда шлём новое. БД нет — NotifyMessageStore живёт в памяти </summary>
    public class BotSenderTests
    {
        private readonly FakeMessengerClient _client = new();
        private readonly BotUserModel _user = new() { Id = 1, Messenger = EMessenger.Telegram, ChatId = "10" };

        private static NotifyMessageStore Store(NotifySettings? settings = null) => new(
            settings ?? new NotifySettings(),
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>());

        private BotSender Sender(NotifyMessageStore store) => new(new MessengerHub(new IMessengerClient[] { _client }), store);

        [Fact]
        public async Task Notify_FirstSends_ThenEditsSameMessage()
        {
            var sender = Sender(Store());

            Assert.True(await sender.NotifyAsync(_user, "10%"));
            Assert.True(await sender.NotifyAsync(_user, "20%"));

            Assert.Single(_client.Sent);
            Assert.Equal(("m1", "20%"), Assert.Single(_client.Edited));
        }

        [Fact]
        public async Task Notify_SlotsAreIndependent()
        {
            var sender = Sender(Store());
            await sender.NotifyAsync(_user, "a", "slot1");
            await sender.NotifyAsync(_user, "b", "slot2");

            Assert.Equal(2, _client.Sent.Count);
            Assert.Empty(_client.Edited);
        }

        [Fact]
        public async Task Notify_CannotEdit_SendsNew()
        {
            var sender = Sender(Store());
            await sender.NotifyAsync(_user, "a");

            _client.CanEdit = false;
            Assert.True(await sender.NotifyAsync(_user, "b"));

            Assert.Equal(2, _client.Sent.Count);
        }

        [Fact]
        public async Task Notify_BuriedUnderMessages_SendsNew()
        {
            var store = Store(new NotifySettings { EditMaxMessagesAfter = 2 });
            var sender = Sender(store);
            await sender.NotifyAsync(_user, "a");

            store.OnChatMessage(_user.Id);
            store.OnChatMessage(_user.Id);
            await sender.NotifyAsync(_user, "b"); // ровно лимит — ещё правим
            Assert.Single(_client.Sent);

            store.OnChatMessage(_user.Id);
            await sender.NotifyAsync(_user, "c");
            Assert.Equal(2, _client.Sent.Count);
        }

        [Fact]
        public async Task Notify_DisabledMessenger_ReturnsFalse()
        {
            _client.IsEnabled = false;
            Assert.False(await Sender(Store()).NotifyAsync(_user, "a"));
            Assert.Empty(_client.Sent);
        }

        [Fact]
        public async Task TryEdit_NeverSendsNew()
        {
            var sender = Sender(Store());
            Assert.False(await sender.TryEditNotifyAsync(_user, "нечего править"));
            Assert.Empty(_client.Sent);

            await sender.NotifyAsync(_user, "a");
            Assert.True(await sender.TryEditNotifyAsync(_user, "b"));

            _client.CanEdit = false;
            Assert.False(await sender.TryEditNotifyAsync(_user, "c"));

            // слот забыт: даже если правка снова возможна, старое сообщение не трогаем
            _client.CanEdit = true;
            Assert.False(await sender.TryEditNotifyAsync(_user, "d"));
            Assert.Single(_client.Sent);
        }

        [Fact]
        public async Task SilentEdit_IgnoresEditMaxAge()
        {
            var store = Store(new NotifySettings { EditMaxAgeMinutes = -1 }); // любое сообщение уже "давнее"
            await store.RememberAsync(1, "s", "m1");

            Assert.Null(await store.GetEditableAsync(1, "s"));
            Assert.NotNull(await store.GetForSilentEditAsync(1, "s", TimeSpan.FromHours(1)));
        }

        [Fact]
        public async Task Send_NotifyResponse_GoesInlineInTelegram_AndCanBeEdited()
        {
            var sender = Sender(Store());
            var response = new BotResponse().AddText("экран").AsNotify("s");
            response.AddButton("Обновить", "refresh");

            Assert.True(await sender.SendAsync(_user, response));
            Assert.True(Assert.Single(_client.Sent).InlineKeyboard);

            Assert.True(await sender.NotifyAsync(_user, "новый текст", "s"));
            Assert.Single(_client.Sent);
        }

        [Fact]
        public void UsesInlineKeyboard_OnlyNotifyWithinLimits()
        {
            static BotResponse Make(string action, bool notify)
            {
                var r = new BotResponse();
                r.AddButton("Кнопка", action);
                return notify ? r.AsNotify() : r;
            }

            var vkUser = new BotUserModel { Id = 2, Messenger = EMessenger.Vk };

            Assert.True(BotSender.UsesInlineKeyboard(_user, Make("ok", notify: true)));
            Assert.False(BotSender.UsesInlineKeyboard(_user, Make("ok", notify: false)));
            Assert.True(BotSender.UsesInlineKeyboard(vkUser, Make("ok", notify: true)));
            Assert.False(BotSender.UsesInlineKeyboard(vkUser, Make("ok", notify: false)));
            Assert.False(BotSender.UsesInlineKeyboard(vkUser, Make(new string('a', 250), notify: true)));
            Assert.False(BotSender.UsesInlineKeyboard(_user, Make(new string('a', 65), notify: true)));
        }
    }
}
