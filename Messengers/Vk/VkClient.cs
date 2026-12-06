using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using VkNet;
using VkNet.Enums.StringEnums;
using VkNet.Model;
using VkNet.Utils;

namespace CoreBotEngine.Messengers.Vk
{
    public class VkSettings
    {
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// Ключ сообщества (Управление -> Работа с API -> Ключи доступа). Env: Bot__Vk__Token
        /// Права: управление сообществом, сообщения сообщества, фотографии, документы.
        /// </summary>
        public string Token { get; set; } = "";

        /// <summary> id сообщества. 0 — определим сами по токену </summary>
        public long GroupId { get; set; } = 0;

        public int PollWaitSeconds { get; set; } = 25;
    }

    /// <summary> Обёртка над VkNet: авторизация токеном сообщества, отправка, маппинг апдейтов </summary>
    public class VkClient(VkSettings settings, IHttpClientFactory httpFactory) : IMessengerClient
    {
        public const long ChatPeerIdStart = 2000000000;

        /// <summary> Версия API для прямых вызовов (как в настройках Long Poll сообщества) </summary>
        public const string ApiVersion = "5.199";

        private static readonly Regex MentionRegex = new(@"^\[(club|public)\d+\|[^\]]*\]\s*,?\s*", RegexOptions.Compiled);

        private readonly VkApi _api = new();
        private readonly SemaphoreSlim _authLock = new(1, 1);
        private bool _authorized;
        private ulong _groupId;

        /// <summary> Локальный файл -> загруженное вложение ВК (грузим один раз) </summary>
        private readonly ConcurrentDictionary<string, MediaAttachment> _attachments = new();

        public EMessenger Messenger => EMessenger.Vk;

        public bool IsEnabled => settings.Enabled && !string.IsNullOrWhiteSpace(settings.Token);

        /// <summary> Клиент библиотеки — для всего, чего нет в IMessengerClient </summary>
        public VkApi Api => _api;

        public async Task EnsureAuthorizedAsync(CancellationToken ct = default)
        {
            if (_authorized) return;

            await _authLock.WaitAsync(ct);
            try
            {
                if (_authorized) return;
                await _api.AuthorizeAsync(new ApiAuthParams { AccessToken = settings.Token }, ct);
                _authorized = true;
            }
            finally
            {
                _authLock.Release();
            }
        }

        public async Task<ulong> GetGroupIdAsync(CancellationToken ct = default)
        {
            if (_groupId > 0) return _groupId;
            if (settings.GroupId > 0) return _groupId = (ulong)settings.GroupId;

            await EnsureAuthorizedAsync(ct);

            // с ключом сообщества groups.getById без параметров возвращает само сообщество
            var groups = await _api.Groups.GetByIdAsync(null!, null!, null!, token: ct);
            var id = groups.FirstOrDefault()?.Id ?? 0;

            if (id <= 0) throw new MessengerApiException("VK: can't resolve group id from token. Set Bot__Vk__GroupId");

            return _groupId = (ulong)id;
        }

        public async Task<string?> SendAsync(string chatId, BotOutgoingMessage message, CancellationToken ct = default)
        {
            await EnsureAuthorizedAsync(ct);

            var peerId = long.Parse(chatId);

            try
            {
                return await SendCoreAsync(peerId, message, useCache: true, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException && message.Media.Any(m => _attachments.ContainsKey(m.Source)))
            {
                // кэшированное вложение могло стать недоступным — грузим заново
                Log.Warning("[VK] send with cached attachments failed ({Err}), re-upload", ex.Message);
                foreach (var m in message.Media) _attachments.TryRemove(m.Source, out _);
                return await SendCoreAsync(peerId, message, useCache: false, ct);
            }
        }

        /// <summary>
        /// messages.edit напрямую через HTTP (как saveMessagesPhoto). ВК даёт редактировать сообщения не старше 24 ч.
        /// Клавиатуру не передаём — обычная клавиатура ВК висит на диалоге и не меняется.
        /// </summary>
        public async Task<bool> EditTextAsync(string chatId, string messageId, string text, CancellationToken ct = default, BotKeyboard? inlineKeyboard = null)
        {
            if (!long.TryParse(messageId, out var id) || id <= 0) return false;

            var form = new Dictionary<string, string>
            {
                ["peer_id"] = chatId,
                ["message_id"] = id.ToString(),
                ["message"] = MessengerTextHelper.Cut(text),
                ["keep_forward_messages"] = "1",
                ["keep_snippets"] = "1",
                ["dont_parse_links"] = "1",
                ["group_id"] = (await GetGroupIdAsync(ct)).ToString(),
                ["access_token"] = settings.Token,
                ["v"] = ApiVersion,
            };

            var http = httpFactory.CreateClient();
            using var content = new FormUrlEncodedContent(form);
            using var resp = await http.PostAsync("https://api.vk.com/method/messages.edit", content, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);

            var err = JsonNode.Parse(raw)?["error"];
            if (err != null)
            {
                // 909 — слишком старое, 15/100 — нет доступа / нет такого сообщения
                Log.Information("[VK] edit {MessageId} in {Peer} failed {Code}: {Err}", messageId, chatId, err["error_code"].Str(), err["error_msg"].Str());
                return false;
            }

            return true;
        }

        private async Task<string?> SendCoreAsync(long peerId, BotOutgoingMessage message, bool useCache, CancellationToken ct)
        {
            var text = MessengerTextHelper.Cut(message.Text);
            var attachments = new List<MediaAttachment>();

            foreach (var media in message.Media)
            {
                // по ссылке ВК вложить не даёт — отдаём ссылкой
                if (media.IsUrl)
                {
                    text += "\n" + media.Source;
                    continue;
                }

                try
                {
                    attachments.Add(await GetAttachmentAsync(media, peerId, useCache, ct));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning("[VK] upload {Type} {Source}: {Err}", media.Type, media.Source, ex.Message);
                }
            }

            var prm = new MessagesSendParams
            {
                PeerId = peerId,
                RandomId = Random.Shared.Next(1, int.MaxValue),
                Message = text,
            };

            if (attachments.Count > 0) prm.Attachments = attachments;

            if (message.Keyboard is { IsEmpty: false } kb)
            {
                prm.Keyboard = BuildKeyboard(kb, withPayload: true) ?? BuildKeyboard(kb, withPayload: false);
            }

            var messageId = await _api.Messages.SendAsync(prm, ct);
            return messageId > 0 ? messageId.ToString() : null;
        }

        private async Task<MediaAttachment> GetAttachmentAsync(BotMedia media, long peerId, bool useCache, CancellationToken ct)
        {
            if (useCache && _attachments.TryGetValue(media.Source, out var cached)) return cached;

            MediaAttachment attachment;

            if (media.Type == EBotMediaType.Voice)
            {
                var server = await _api.Docs.GetMessagesUploadServerAsync(peerId, DocMessageType.AudioMessage, ct);
                var uploaded = await UploadAsync(server.UploadUrl, "file", media.Source, ct);
                var file = JsonNode.Parse(uploaded)?["file"].Str()
                    ?? throw new MessengerApiException("VK: voice upload failed: " + uploaded);

                var saved = await _api.Docs.SaveAsync(file, Path.GetFileNameWithoutExtension(media.Source), token: ct);
                attachment = saved.FirstOrDefault()?.Instance
                    ?? throw new MessengerApiException("VK: docs.save returned nothing");
            }
            else
            {
                // peer_id явно: у VkNet параметр назван groupId, а API ждёт peer_id
                var server = await _api.CallAsync<UploadServerInfo>("photos.getMessagesUploadServer",
                    new VkParameters { { "peer_id", peerId } }, token: ct);

                var uploaded = await UploadAsync(server.UploadUrl, "photo", media.Source, ct);

                // Не через _api.Photo.SaveMessagesPhotoAsync: VkNet 1.78 падает на новом размере фото "base"
                attachment = await SaveMessagesPhotoRawAsync(uploaded, ct);
            }

            _attachments[media.Source] = attachment;
            return attachment;
        }

        private async Task<string> UploadAsync(string uploadUrl, string field, string path, CancellationToken ct)
        {
            var http = httpFactory.CreateClient();

            await using var stream = File.OpenRead(path);

            // Заголовок руками: .NET по умолчанию дописывает filename*=utf-8'', и загрузчик фото ВК файл не видит
            var fileName = Path.GetFileName(path);
            if (fileName.Any(c => c > 127)) fileName = "file" + Path.GetExtension(path);

            var file = new StreamContent(stream);
            file.Headers.ContentType = new MediaTypeHeaderValue(GetMimeType(path));
            file.Headers.ContentDisposition = new ContentDispositionHeaderValue("form-data")
            {
                Name = $"\"{field}\"",
                FileName = $"\"{fileName}\"",
            };

            using var form = new MultipartFormDataContent();
            form.Add(file);

            using var resp = await http.PostAsync(uploadUrl, form, ct);
            resp.EnsureSuccessStatusCode();
            return await resp.Content.ReadAsStringAsync(ct);
        }

        private static string GetMimeType(string path) => Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".jpg" or ".jpeg" => "image/jpeg",
            ".png" => "image/png",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".ogg" or ".oga" or ".opus" => "audio/ogg",
            ".mp3" => "audio/mpeg",
            _ => "application/octet-stream",
        };

        /// <summary>
        /// photos.saveMessagesPhoto напрямую через HTTP и сборка вложения photo{owner}_{id}_{key} самим —
        /// модель Photo в VkNet не знает новые типы размеров и падает на десериализации.
        /// </summary>
        private async Task<MediaAttachment> SaveMessagesPhotoRawAsync(string uploadResponse, CancellationToken ct)
        {
            var up = JsonNode.Parse(uploadResponse);
            var photo = up?["photo"].Str();

            if (string.IsNullOrEmpty(photo) || photo == "[]")
            {
                throw new MessengerApiException("VK: photo upload returned empty photo: " + uploadResponse);
            }

            var form = new Dictionary<string, string>
            {
                ["photo"] = photo,
                ["server"] = up?["server"].Str() ?? "",
                ["hash"] = up?["hash"].Str() ?? "",
                ["access_token"] = settings.Token,
                ["v"] = ApiVersion,
            };

            var http = httpFactory.CreateClient();
            using var content = new FormUrlEncodedContent(form);
            using var resp = await http.PostAsync("https://api.vk.com/method/photos.saveMessagesPhoto", content, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            var node = JsonNode.Parse(raw);

            var err = node?["error"];
            if (err != null)
            {
                throw new MessengerApiException($"VK photos.saveMessagesPhoto error {err["error_code"].Str()}: {err["error_msg"].Str()}");
            }

            var saved = (node?["response"] as JsonArray)?.FirstOrDefault()
                ?? throw new MessengerApiException("VK: photos.saveMessagesPhoto returned nothing: " + raw);

            return new Photo
            {
                Id = saved["id"].Long(),
                OwnerId = saved["owner_id"].Long(),
                AccessKey = saved["access_key"].Str(),
            };
        }

        /// <summary>
        /// Обычная клавиатура ВК: до 10 рядов, до 5 в ряду, до 40 кнопок.
        /// action кладём в payload. Если payload не влез в лимиты ВК — без него, движок найдёт action по тексту кнопки.
        /// </summary>
        private static MessageKeyboard? BuildKeyboard(BotKeyboard kb, bool withPayload)
        {
            try
            {
                var builder = new KeyboardBuilder();
                int total = 0, rows = 0;

                foreach (var row in kb.Rows.Where(r => r.Count > 0))
                {
                    if (rows >= 10 || total >= 40) break;
                    if (rows > 0) builder.AddLine();

                    foreach (var b in row.Take(5))
                    {
                        if (total >= 40) break;
                        builder.AddButton(MessengerTextHelper.CutChars(b.Text, 40), withPayload ? b.Command : "", KeyboardButtonColor.Default);
                        total++;
                    }

                    rows++;
                }

                return builder.Build();
            }
            catch (Exception ex)
            {
                Log.Warning("[VK] keyboard build (payload={WithPayload}): {Err}", withPayload, ex.Message);
                return null;
            }
        }

        public async Task<string?> GetUserNameAsync(string userId, CancellationToken ct = default)
        {
            await EnsureAuthorizedAsync(ct);
            var users = await _api.Users.GetAsync(new[] { long.Parse(userId) }, token: ct);
            return users.FirstOrDefault()?.FirstName;
        }

        /// <summary> message_new -> BotIncomingMessage. null если не от юзера </summary>
        public static BotIncomingMessage? Map(MessageNew update, ulong groupId)
        {
            var m = update.Message;
            if (m?.FromId is not > 0) return null; // сообщения от сообществ игнорим

            var fromId = m.FromId.Value;
            var peerId = m.PeerId ?? fromId;
            var isGroupChat = peerId >= ChatPeerIdStart;

            var botAdded = isGroupChat
                && m.Action?.Type == MessageAction.ChatInviteUser
                && m.Action.MemberId == -(long)groupId;

            return new BotIncomingMessage
            {
                Messenger = EMessenger.Vk,
                ChatId = peerId.ToString(),
                UserId = fromId.ToString(),
                Text = MentionRegex.Replace(m.Text ?? "", "").Trim(),
                Command = ParsePayload(m.Payload),
                IsGroupChat = isGroupChat,
                IsBotAddedToGroup = botAdded,
            };
        }

        /// <summary>
        /// KeyboardBuilder кладёт action в {"button":"..."}. Кнопка "Начать" присылает {"command":"start"}.
        /// </summary>
        private static string? ParsePayload(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) return null;

            try
            {
                if (JsonNode.Parse(payload) is not JsonObject obj) return null;

                if (obj["command"].Str() == "start") return "/start";

                foreach (var key in new[] { "button", "a" })
                {
                    var v = obj[key].Str();
                    if (!string.IsNullOrEmpty(v)) return v;
                }

                foreach (var kv in obj)
                {
                    var v = kv.Value.Str();
                    if (!string.IsNullOrEmpty(v)) return v;
                }
            }
            catch
            {
                // кривой payload — работаем как с текстом
            }

            return null;
        }
    }
}
