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
        private string? _groupScreenName;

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

        /// <summary>
        /// Ссылка, которая сразу открывает окно оформления VK Донат: https://vk.ru/{логин}?w=donut_payment-{id}.
        /// Логин не узнали — club{id}, тоже работает.
        /// </summary>
        public async Task<string> GetDonutUrlAsync(CancellationToken ct = default)
        {
            var id = await GetGroupIdAsync(ct);
            return BuildDonutUrl(await GetGroupScreenNameAsync(id, ct), id);
        }

        public static string BuildDonutUrl(string? screenName, ulong groupId) =>
            $"https://vk.ru/{(string.IsNullOrWhiteSpace(screenName) ? "club" + groupId : screenName)}?w=donut_payment-{groupId}";

        /// <summary> Логин (короткий адрес) сообщества. Запоминаем до перезапуска. null — узнать не удалось </summary>
        private async Task<string?> GetGroupScreenNameAsync(ulong groupId, CancellationToken ct)
        {
            if (_groupScreenName != null) return _groupScreenName;

            try
            {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["group_id"] = groupId.ToString(),
                    ["access_token"] = settings.Token,
                    ["v"] = ApiVersion,
                });
                var http = httpFactory.CreateClient();
                using var resp = await http.PostAsync("https://api.vk.com/method/groups.getById", content, ct);
                var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));

                // 5.199 — { groups: [...] }, в старых версиях — сразу массив
                var response = node?["response"];
                var groups = response as JsonArray ?? response?["groups"] as JsonArray;
                var name = groups?.FirstOrDefault()?["screen_name"].Str();

                if (!string.IsNullOrWhiteSpace(name)) return _groupScreenName = name;
                Log.Warning("[VK] can't get group screen name: {Err}", node?["error"]?["error_msg"].Str() ?? "empty");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("[VK] can't get group screen name: {Err}", ex.Message);
            }

            return null;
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
        /// Обычная клавиатура висит на диалоге и не меняется, а inline-кнопки передаём заново — иначе при правке они пропадут.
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

            if (inlineKeyboard is { IsEmpty: false }) form["keyboard"] = BuildInlineJson(inlineKeyboard, await IsCallbackEnabledAsync(ct));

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

        /// <summary> messages.send напрямую через HTTP с готовым JSON клавиатуры. null — ВК вернул ошибку, сообщение не отправлено </summary>
        private async Task<string?> TrySendRawAsync(long peerId, string text, string keyboardJson, string attachment, CancellationToken ct)
        {
            var form = new Dictionary<string, string>
            {
                ["peer_id"] = peerId.ToString(),
                ["random_id"] = Random.Shared.Next(1, int.MaxValue).ToString(),
                ["message"] = text,
                ["keyboard"] = keyboardJson,
                ["access_token"] = settings.Token,
                ["v"] = ApiVersion,
            };
            if (attachment.Length > 0) form["attachment"] = attachment;

            using var content = new FormUrlEncodedContent(form);
            var http = httpFactory.CreateClient();
            using var resp = await http.PostAsync("https://api.vk.com/method/messages.send", content, ct);
            var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));

            var err = node?["error"];
            if (err == null) return node?["response"].Str();

            Log.Warning("[VK] send with custom keyboard failed {Code}: {Err}", err["error_code"].Str(), err["error_msg"].Str());
            return null;
        }

        #region Inline-кнопки

        public const int MaxInlineButtons = 10;
        public const int MaxInlineRows = 6;
        public const int MaxPayloadLength = 255;

        /// <summary> Ключ payload inline-кнопок — отличаем их от кнопок нижней клавиатуры ({"button": ...}) </summary>
        private const string InlinePayloadKey = "inline";

        private static readonly TimeSpan CallbackCheckInterval = TimeSpan.FromMinutes(5);
        private bool _callbackEnabled;
        private DateTime _callbackCheckedAt;

        /// <summary> Влезает ли клавиатура в лимиты inline ВК: до 6 рядов по 5, всего до 10 кнопок, payload до 255 символов </summary>
        public static bool CanBeInline(BotKeyboard kb)
        {
            var rows = kb.Rows.Where(r => r.Count > 0).ToList();

            return rows.Count <= MaxInlineRows
                && rows.Sum(r => r.Count) <= MaxInlineButtons
                && rows.All(r => r.Count <= 5 && r.All(b => !string.IsNullOrEmpty(b.Command) && InlinePayload(b).Length <= MaxPayloadLength));
        }

        private static string InlinePayload(BotButton b) => new JsonObject { [InlinePayloadKey] = b.Command }.ToJsonString(JsonNodeHelper.Options);

        /// <summary> callback = true — нажатие приходит событием message_event, false — сообщением от юзера с текстом кнопки </summary>
        public static string BuildInlineJson(BotKeyboard kb, bool callback)
        {
            var rows = new JsonArray();

            foreach (var row in kb.Rows.Where(r => r.Count > 0))
            {
                var buttons = new JsonArray();
                foreach (var b in row)
                {
                    buttons.Add((JsonNode)new JsonObject
                    {
                        ["action"] = new JsonObject
                        {
                            ["type"] = callback ? "callback" : "text",
                            ["label"] = MessengerTextHelper.CutChars(b.Text, 40),
                            ["payload"] = InlinePayload(b),
                        },
                        ["color"] = "secondary",
                    });
                }
                rows.Add((JsonNode)buttons);
            }

            return new JsonObject { ["inline"] = true, ["buttons"] = rows }.ToJsonString();
        }

        /// <summary>
        /// Включено ли в Long Poll событие message_event ("Действие с сообщением"). Без него callback-кнопка крутит
        /// ожидание и бот о нажатии не узнает — тогда inline-кнопки делаем обычными текстовыми.
        /// </summary>
        private async Task<bool> IsCallbackEnabledAsync(CancellationToken ct)
        {
            if (DateTime.UtcNow - _callbackCheckedAt < CallbackCheckInterval) return _callbackEnabled;

            var enabled = false;
            try
            {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["group_id"] = (await GetGroupIdAsync(ct)).ToString(),
                    ["access_token"] = settings.Token,
                    ["v"] = ApiVersion,
                });
                var http = httpFactory.CreateClient();
                using var resp = await http.PostAsync("https://api.vk.com/method/groups.getLongPollSettings", content, ct);
                var node = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct));

                var value = node?["response"]?["events"]?["message_event"].Str();
                enabled = value is "1" or "true";

                if (!enabled)
                {
                    Log.Warning("[VK] событие message_event («Действие с сообщением») выключено в Long Poll API — inline-кнопки будут "
                        + "отправлять сообщение от юзера. {Err}", node?["error"]?["error_msg"].Str() ?? "");
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("[VK] getLongPollSettings: {Err}", ex.Message);
            }

            _callbackEnabled = enabled;
            _callbackCheckedAt = DateTime.UtcNow;
            return enabled;
        }

        /// <summary> message_event (нажата callback-кнопка) -> BotIncomingMessage. null — не наша кнопка </summary>
        public static BotIncomingMessage? MapCallback(string json)
        {
            var obj = JsonNode.Parse(json)?["object"];
            var userId = obj?["user_id"].Long() ?? 0;
            var command = ParsePayload(obj?["payload"].Str());
            if (userId <= 0 || string.IsNullOrEmpty(command)) return null;

            var peerId = obj!["peer_id"].Long(userId);

            return new BotIncomingMessage
            {
                Messenger = EMessenger.Vk,
                ChatId = peerId.ToString(),
                UserId = userId.ToString(),
                Command = command,
                CallbackId = obj["event_id"].Str(),
                IsInlineButton = true,
                IsGroupChat = peerId >= ChatPeerIdStart,
            };
        }

        /// <summary> Убрать "ожидание" с нажатой callback-кнопки. Ошибки только в лог </summary>
        public async Task AnswerCallbackAsync(BotIncomingMessage msg, CancellationToken ct = default)
        {
            try
            {
                using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["event_id"] = msg.CallbackId ?? "",
                    ["user_id"] = msg.UserId,
                    ["peer_id"] = msg.ChatId,
                    ["access_token"] = settings.Token,
                    ["v"] = ApiVersion,
                });
                var http = httpFactory.CreateClient();
                using var resp = await http.PostAsync("https://api.vk.com/method/messages.sendMessageEventAnswer", content, ct);

                var err = JsonNode.Parse(await resp.Content.ReadAsStringAsync(ct))?["error"];
                if (err != null) Log.Warning("[VK] answer callback {Code}: {Err}", err["error_code"].Str(), err["error_msg"].Str());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("[VK] answer callback: {Err}", ex.Message);
            }
        }

        /// <summary> Нажата inline-кнопка текстового типа (message_event выключен) </summary>
        private static bool IsInlinePayload(string? payload)
        {
            if (string.IsNullOrWhiteSpace(payload)) return false;
            try { return JsonNode.Parse(payload) is JsonObject obj && obj.ContainsKey(InlinePayloadKey); }
            catch (System.Text.Json.JsonException) { return false; }
        }

        #endregion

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

            if (message.InlineKeyboard && message.Keyboard is { IsEmpty: false } inline)
            {
                // ToString() вложения VkNet — "photo{owner}_{id}_{key}", как ждёт API
                var sentId = await TrySendRawAsync(peerId, text, BuildInlineJson(inline, await IsCallbackEnabledAsync(ct)),
                    string.Join(",", attachments.Select(a => a.ToString())), ct);
                if (sentId != null) return sentId;
                // ВК не принял inline — ниже уйдёт с обычной клавиатурой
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
                IsInlineButton = IsInlinePayload(m.Payload),
                IsGroupChat = isGroupChat,
                IsBotAddedToGroup = botAdded,
            };
        }

        /// <summary>
        /// Запасной разбор message_new из сырого json — когда VkNet не смог распарсить апдейт
        /// (например, неизвестный ему размер фото "base" во вложении репоста). Берём только нужные поля.
        /// </summary>
        public static BotIncomingMessage? MapRaw(string json, ulong groupId)
        {
            try
            {
                if (JsonNode.Parse(json)?["object"]?["message"] is not JsonObject m) return null;
                if (!long.TryParse(m["from_id"]?.ToString(), out var fromId) || fromId <= 0) return null;

                var peerId = long.TryParse(m["peer_id"]?.ToString(), out var p) ? p : fromId;
                var isGroupChat = peerId >= ChatPeerIdStart;
                var payload = m["payload"]?.ToString();

                var action = m["action"];
                var botAdded = isGroupChat
                    && action?["type"]?.ToString() == "chat_invite_user"
                    && long.TryParse(action?["member_id"]?.ToString(), out var memberId)
                    && memberId == -(long)groupId;

                return new BotIncomingMessage
                {
                    Messenger = EMessenger.Vk,
                    ChatId = peerId.ToString(),
                    UserId = fromId.ToString(),
                    Text = MentionRegex.Replace(m["text"]?.ToString() ?? "", "").Trim(),
                    Command = ParsePayload(payload),
                    IsInlineButton = IsInlinePayload(payload),
                    IsGroupChat = isGroupChat,
                    IsBotAddedToGroup = botAdded,
                };
            }
            catch
            {
                return null;
            }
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
