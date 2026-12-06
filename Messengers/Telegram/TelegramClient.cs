using System.Collections.Concurrent;
using Telegram.Bot;
using Telegram.Bot.Exceptions;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace CoreBotEngine.Messengers.Telegram
{
    public class TelegramSettings
    {
        public bool Enabled { get; set; } = true;

        /// <summary> Токен от @BotFather. Env: Bot__Telegram__Token </summary>
        public string Token { get; set; } = "";
    }

    /// <summary> Обёртка над Telegram.Bot: отправка ответов и маппинг апдейтов в BotIncomingMessage </summary>
    public class TelegramClient : IMessengerClient
    {
        private readonly TelegramSettings _settings;
        private readonly TelegramBotClient? _bot;

        /// <summary> Локальный файл -> file_id в ТГ. Файл грузится один раз, дальше шлём по id </summary>
        private readonly ConcurrentDictionary<string, string> _fileIds = new();

        public TelegramClient(TelegramSettings settings)
        {
            _settings = settings;
            if (IsEnabled) _bot = new TelegramBotClient(settings.Token);
        }

        public EMessenger Messenger => EMessenger.Telegram;

        public bool IsEnabled => _settings.Enabled && !string.IsNullOrWhiteSpace(_settings.Token);

        /// <summary> Клиент библиотеки — для всего, чего нет в IMessengerClient (оплаты звёздами, инлайн и т.д.) </summary>
        public ITelegramBotClient Bot => _bot ?? throw new InvalidOperationException("Telegram is disabled (no token)");

        /// <summary> id и username бота (заполняются при старте поллинга) </summary>
        public long BotId { get; private set; }
        public string? BotUserName { get; private set; }

        public void SetMe(long id, string? userName)
        {
            BotId = id;
            BotUserName = userName;
        }

        public async Task<string?> SendAsync(string chatId, BotOutgoingMessage message, CancellationToken ct = default)
        {
            var chat = new ChatId(long.Parse(chatId));

            foreach (var media in message.Media)
            {
                try { await SendMediaAsync(chat, media, ct); }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning("[Telegram] send {Type} {Source}: {Err}", media.Type, media.Source, ex.Message);
                }
            }

            ReplyMarkup? markup = null;

            if (message.InlineKeyboard && message.Keyboard is { IsEmpty: false } ikb)
            {
                // inline-кнопки под сообщением: нажатие приходит callback'ом с action (Command), сообщение можно править
                markup = BuildInline(ikb);
            }
            // Обычная (reply) клавиатура: юзер жмёт кнопку -> приходит её текст,
            // движок по LastKeyboardJson превращает текст в action
            else if (message.Keyboard is { IsEmpty: false } kb)
            {
                markup = new ReplyKeyboardMarkup(
                    kb.Rows
                        .Where(r => r.Count > 0)
                        .Select(r => r.Select(b => new KeyboardButton(b.Text))))
                {
                    ResizeKeyboard = true,
                    IsPersistent = true,
                };
            }

            var sent = await Bot.SendMessage(chat, MessengerTextHelper.Cut(message.Text), replyMarkup: markup, cancellationToken: ct);
            return sent.Id.ToString();
        }

        /// <summary> callback_data в ТГ — не больше 64 байт </summary>
        public const int MaxCallbackDataBytes = 64;

        public static bool CanBeInline(BotKeyboard kb) =>
            kb.Rows.SelectMany(r => r).All(b => !string.IsNullOrEmpty(b.Command)
                && System.Text.Encoding.UTF8.GetByteCount(b.Command) <= MaxCallbackDataBytes);

        private static InlineKeyboardMarkup BuildInline(BotKeyboard kb) => new(
            kb.Rows
                .Where(r => r.Count > 0)
                .Select(r => r.Select(b => InlineKeyboardButton.WithCallbackData(b.Text, b.Command))));

        public async Task<bool> EditTextAsync(string chatId, string messageId, string text, CancellationToken ct = default, BotKeyboard? inlineKeyboard = null)
        {
            if (!int.TryParse(messageId, out var id)) return false;

            try
            {
                // inline-кнопки передаём заново — иначе ТГ их уберёт
                var markup = inlineKeyboard is { IsEmpty: false } kb ? BuildInline(kb) : null;
                await Bot.EditMessageText(new ChatId(long.Parse(chatId)), id, MessengerTextHelper.Cut(text), replyMarkup: markup, cancellationToken: ct);
                return true;
            }
            catch (ApiRequestException ex) when (ex.Message.Contains("not modified", StringComparison.OrdinalIgnoreCase))
            {
                // тот же текст — считаем, что всё ок
                return true;
            }
            catch (ApiRequestException ex)
            {
                // удалено, слишком старое (48 ч), не текстовое и т.п.
                Log.Information("[Telegram] edit {MessageId} in {Chat} failed: {Err}", messageId, chatId, ex.Message);
                return false;
            }
        }

        private async Task SendMediaAsync(ChatId chat, BotMedia media, CancellationToken ct)
        {
            if (media.IsUrl)
            {
                await SendByTypeAsync(chat, media.Type, InputFile.FromUri(media.Source), ct);
                return;
            }

            if (_fileIds.TryGetValue(media.Source, out var fileId))
            {
                try
                {
                    await SendByTypeAsync(chat, media.Type, InputFile.FromFileId(fileId), ct);
                    return;
                }
                catch (ApiRequestException)
                {
                    // file_id протух — грузим заново
                    _fileIds.TryRemove(media.Source, out _);
                }
            }

            await using var stream = File.OpenRead(media.Source);
            var sent = await SendByTypeAsync(chat, media.Type, InputFile.FromStream(stream, Path.GetFileName(media.Source)), ct);

            var newFileId = media.Type == EBotMediaType.Voice
                ? sent.Voice?.FileId
                : sent.Photo?.LastOrDefault()?.FileId;

            if (!string.IsNullOrEmpty(newFileId)) _fileIds[media.Source] = newFileId;
        }

        private Task<Message> SendByTypeAsync(ChatId chat, EBotMediaType type, InputFile file, CancellationToken ct)
            => type == EBotMediaType.Voice
                ? Bot.SendVoice(chat, file, cancellationToken: ct)
                : Bot.SendPhoto(chat, file, cancellationToken: ct);

        public Task<string?> GetUserNameAsync(string userId, CancellationToken ct = default)
            => Task.FromResult<string?>(null); // имя приходит прямо в апдейте

        /// <summary> Апдейт ТГ -> BotIncomingMessage. null если апдейт не интересен </summary>
        public static BotIncomingMessage? Map(Update update, long botId)
        {
            if (update.CallbackQuery is { } cq)
            {
                return new BotIncomingMessage
                {
                    Messenger = EMessenger.Telegram,
                    CallbackId = cq.Id,
                    ChatId = (cq.Message?.Chat.Id ?? cq.From.Id).ToString(),
                    UserId = cq.From.Id.ToString(),
                    Command = cq.Data ?? "",
                    Text = "",
                    FirstName = cq.From.FirstName,
                    LastName = cq.From.LastName,
                    UserName = cq.From.Username,
                    IsGroupChat = cq.Message != null && IsGroup(cq.Message.Chat),
                };
            }

            if (update.Message is { } msg)
            {
                var isGroup = IsGroup(msg.Chat);
                var botAdded = isGroup && botId != 0 && msg.NewChatMembers?.Any(u => u.Id == botId) == true;

                if (msg.From?.IsBot == true && !botAdded) return null;

                return new BotIncomingMessage
                {
                    Messenger = EMessenger.Telegram,
                    ChatId = msg.Chat.Id.ToString(),
                    UserId = (msg.From?.Id ?? msg.Chat.Id).ToString(),
                    Text = msg.Text ?? msg.Caption ?? "",
                    FirstName = msg.From?.FirstName,
                    LastName = msg.From?.LastName,
                    UserName = msg.From?.Username,
                    IsGroupChat = isGroup,
                    IsBotAddedToGroup = botAdded,
                };
            }

            return null;
        }

        private static bool IsGroup(Chat chat) => chat.Type is ChatType.Group or ChatType.Supergroup;
    }
}
