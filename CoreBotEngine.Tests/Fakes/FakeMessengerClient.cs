using CoreBotEngine.Messengers;

namespace CoreBotEngine.Tests
{
    public class FakeMessengerClient : IMessengerClient
    {
        public EMessenger Messenger { get; init; } = EMessenger.Telegram;

        public bool IsEnabled { get; set; } = true;

        /// <summary> Что вернёт EditTextAsync </summary>
        public bool CanEdit { get; set; } = true;

        public List<BotOutgoingMessage> Sent { get; } = new();

        public List<(string MessageId, string Text)> Edited { get; } = new();

        public Task<string?> SendAsync(string chatId, BotOutgoingMessage message, CancellationToken ct = default)
        {
            Sent.Add(message);
            return Task.FromResult<string?>("m" + Sent.Count);
        }

        public Task<bool> EditTextAsync(string chatId, string messageId, string text, CancellationToken ct = default, BotKeyboard? inlineKeyboard = null)
        {
            if (CanEdit) Edited.Add((messageId, text));
            return Task.FromResult(CanEdit);
        }

        public Task<string?> GetUserNameAsync(string userId, CancellationToken ct = default) => Task.FromResult<string?>("Имя");
    }
}
