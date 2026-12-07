using CoreBotEngine.Configs;
using CoreBotEngine.Messengers;
using CoreBotEngine.Messengers.Telegram;
using CoreBotEngine.Messengers.Vk;

namespace CoreBotEngine.Engine
{
    /// <summary>
    /// Групповые чаты (беседы). Румы там не работают — бот только представляется:
    /// когда его добавили в чат и на /start. Остальные сообщения игнорируются.
    /// Текст — Bot:GroupGreeting (env Bot__GroupGreeting), {link} заменяется ссылкой на личку с ботом.
    /// </summary>
    public class GroupChatHandler(BotEngineSettings settings, MessengerHub hub, TelegramClient telegram, VkClient vk)
    {
        public async Task HandleAsync(BotIncomingMessage msg, CancellationToken ct)
        {
            var isStart = msg.Text.TrimStart().StartsWith("/start", StringComparison.OrdinalIgnoreCase);
            if (!msg.IsBotAddedToGroup && !isStart) return;

            if (string.IsNullOrWhiteSpace(settings.GroupGreeting)) return;

            var text = settings.GroupGreeting
                .Replace("\\n", "\n")
                .Replace("{link}", await GetPrivateLinkAsync(msg.Messenger, ct));

            try
            {
                await hub.Get(msg.Messenger).SendAsync(msg.ChatId, new BotOutgoingMessage { Text = text }, ct);
                Log.Information("[Groups] greeting sent to {Messenger} chat {ChatId}", msg.Messenger, msg.ChatId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("[Groups] greeting to {ChatId} failed: {Err}", msg.ChatId, ex.Message);
            }
        }

        private async Task<string> GetPrivateLinkAsync(EMessenger messenger, CancellationToken ct)
        {
            try
            {
                return messenger == EMessenger.Telegram
                    ? (telegram.BotUserName != null ? "https://t.me/" + telegram.BotUserName : "")
                    : "https://vk.com/im?sel=-" + await vk.GetGroupIdAsync(ct);
            }
            catch
            {
                return "";
            }
        }
    }
}
