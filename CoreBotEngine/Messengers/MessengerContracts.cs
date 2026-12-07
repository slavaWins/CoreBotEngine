namespace CoreBotEngine.Messengers
{
    public enum EMessenger
    {
        Telegram = 1,
        Vk = 2,
    }

    /// <summary> Кнопка: Text — что видит юзер, Command (action) — что прилетит в рум при нажатии </summary>
    public class BotButton
    {
        public string Text { get; set; } = "";
        public string Command { get; set; } = "";

        public BotButton() { }

        public BotButton(string text, string command)
        {
            Text = text;
            Command = command;
        }
    }

    public class BotKeyboard
    {
        public List<List<BotButton>> Rows { get; set; } = new();

        public bool IsEmpty => Rows.Count == 0 || Rows.All(r => r.Count == 0);
    }

    public enum EBotMediaType
    {
        Image = 1,

        /// <summary> Голосовое. Лучше .ogg (Opus) — и ТГ, и ВК покажут как голосовое </summary>
        Voice = 2,
    }

    public class BotMedia
    {
        public EBotMediaType Type { get; set; }

        /// <summary> Абсолютный путь к файлу или http(s) ссылка </summary>
        public string Source { get; set; } = "";

        public bool IsUrl => Source.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                          || Source.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
    }

    public class BotOutgoingMessage
    {
        public string Text { get; set; } = "";

        /// <summary> null — клавиатуру не трогаем (для уведомлений) </summary>
        public BotKeyboard? Keyboard { get; set; }

        /// <summary>
        /// Клавиатура inline-кнопками под сообщением (нажатие = callback с action), а не нижней клавиатурой.
        /// Так делаются notify-сообщения: сообщение с reply-клавиатурой ТГ редактировать не даёт ("message can't be edited").
        /// Ставит BotSender (см. BotSender.UsesInlineKeyboard)
        /// </summary>
        public bool InlineKeyboard { get; set; }

        /// <summary> Картинки и голосовые. Уходят перед текстом (в ВК — вложениями в то же сообщение) </summary>
        public List<BotMedia> Media { get; set; } = new();
    }

    /// <summary> Нормализованное входящее сообщение, одинаковое для ТГ и ВК </summary>
    public class BotIncomingMessage
    {
        public EMessenger Messenger { get; set; }

        /// <summary> Куда отвечать: chat.id в ТГ, peer_id в ВК </summary>
        public string ChatId { get; set; } = "";

        /// <summary> Кто написал: from.id в ТГ, from_id в ВК </summary>
        public string UserId { get; set; } = "";

        public string Text { get; set; } = "";

        /// <summary> action из кнопки (payload в ВК / callback_data в ТГ). null — обычный текст </summary>
        public string? Command { get; set; }

        /// <summary> Нажатие callback-кнопки: id callback_query в ТГ, event_id в ВК </summary>
        public string? CallbackId { get; set; }

        /// <summary> ВК: нажата inline-кнопка под сообщением, а не кнопка нижней клавиатуры </summary>
        public bool IsInlineButton { get; set; }

        public string? FirstName { get; set; }
        public string? LastName { get; set; }
        public string? UserName { get; set; }

        /// <summary> Сообщение из группового чата (не личка). Румы там не работают </summary>
        public bool IsGroupChat { get; set; }

        /// <summary> Бота только что добавили в этот групповой чат </summary>
        public bool IsBotAddedToGroup { get; set; }
    }

    public interface IMessengerClient
    {
        EMessenger Messenger { get; }

        bool IsEnabled { get; }

        /// <summary> Отправить сообщение. Вернёт id текстового сообщения (для редактирования) или null </summary>
        Task<string?> SendAsync(string chatId, BotOutgoingMessage message, CancellationToken ct = default);

        /// <summary>
        /// Заменить текст уже отправленного сообщения бота.
        /// false — отредактировать нельзя (удалено, слишком старое, не найдено) — тогда шлите новое.
        /// inlineKeyboard — inline-кнопки сообщения (без них при правке они пропадут).
        /// </summary>
        Task<bool> EditTextAsync(string chatId, string messageId, string text, CancellationToken ct = default, BotKeyboard? inlineKeyboard = null);

        /// <summary> Имя юзера, если транспорт не отдаёт его в апдейте (ВК) </summary>
        Task<string?> GetUserNameAsync(string userId, CancellationToken ct = default);
    }

    public class MessengerApiException(string message) : Exception(message);

    public class MessengerHub(IEnumerable<IMessengerClient> clients)
    {
        public IMessengerClient Get(EMessenger messenger) =>
            clients.FirstOrDefault(x => x.Messenger == messenger)
            ?? throw new InvalidOperationException("Messenger client not registered: " + messenger);

        public IEnumerable<IMessengerClient> All => clients;
    }

    public static class MessengerTextHelper
    {
        public const int MaxTextLength = 4000;

        public static string Cut(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return "…";
            return text.Length <= MaxTextLength ? text : text[..MaxTextLength] + "…";
        }

        public static string CutChars(string text, int max) => text.Length <= max ? text : text[..max];
    }
}
