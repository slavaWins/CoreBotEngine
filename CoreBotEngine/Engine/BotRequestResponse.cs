using CoreBotEngine.Commons;
using CoreBotEngine.Messengers;
using System.Text.Json;

namespace CoreBotEngine.Engine
{
    /// <summary> Запрос юзера внутри рума (аналог BotControllerReqest) </summary>
    public class BotRequest
    {
        /// <summary> action нажатой кнопки. Пусто — юзер прислал текст (или был редирект) </summary>
        public string Action { get; set; } = "";

        /// <summary> Свободный текст юзера. Пусто, если нажата кнопка </summary>
        public string Text { get; set; } = "";

        /// <summary> Текст как пришёл, без обработки </summary>
        public string RawText { get; set; } = "";

        public BotIncomingMessage Message { get; set; } = new();

        public int RedirectsCount { get; set; }

        public bool Is(string action) => Action == action;

        public bool ActionStartsWith(string prefix) => Action.StartsWith(prefix, StringComparison.Ordinal);
    }

    /// <summary> То что вернёт рум: текст + кнопки (аналог BotControllerResponse) </summary>
    public class BotResponse
    {
        public const int MaxButtonsInRow = 3;
        public const int MaxRowTextLength = 34;

        private readonly BotRequest? _request;

        public BotResponse(BotRequest? request = null)
        {
            _request = request;
        }

        public string Text { get; set; } = "";

        public List<BotMedia> Media { get; } = new();

        public List<List<BotButton>> Rows { get; } = new();

        /// <summary> Не null — после отправки ответ запомнится как notify-сообщение в этом слоте (его потом можно править) </summary>
        public string? NotifySlot { get; set; }

        /// <summary>
        /// Отправить этот ответ как notify-сообщение: оно уйдёт новым сообщением (с клавиатурой),
        /// а дальше BotNotifier.NotifyAsync / BotSender.NotifyAsync с тем же слотом будут его редактировать.
        /// </summary>
        public BotResponse AsNotify(string slot = NotifySlots.Main)
        {
            NotifySlot = slot;
            return this;
        }

        public int ButtonsCount => Rows.Sum(r => r.Count);

        /// <summary>
        /// Добавить кнопку. Если action не указан — action = текст кнопки.
        /// .Is == true, если юзер нажал именно эту кнопку.
        /// </summary>
        public BotButtonRef AddButton(string text, string? action = null)
        {
            action = string.IsNullOrEmpty(action) ? text : action;

            if (Rows.Count == 0) Rows.Add(new List<BotButton>());

            var row = Rows[^1];

            // авто перенос, как в старом движке
            if (row.Count > 0 && (row.Count >= MaxButtonsInRow || row.Sum(b => b.Text.Length) + text.Length > MaxRowTextLength))
            {
                row = new List<BotButton>();
                Rows.Add(row);
            }

            if (Rows.SelectMany(r => r).Any(b => b.Text == text))
            {
                Log.Warning("[BotResponse] Кнопки с одинаковым текстом: '{Text}'. В ТГ сработает только первая", text);
            }

            row.Add(new BotButton(text, action));

            return new BotButtonRef(_request != null && _request.Action == action);
        }

        /// <summary> Перенос на новую строку кнопок </summary>
        public BotResponse AddLine()
        {
            if (Rows.Count > 0 && Rows[^1].Count > 0) Rows.Add(new List<BotButton>());
            return this;
        }

        public BotResponse AddText(string line)
        {
            Text = string.IsNullOrEmpty(Text) ? line : Text + "\n" + line;
            return this;
        }

        /// <summary> Картинка: путь от папки Assets ("Images/demo1.jpg"), абсолютный путь или ссылка </summary>
        public BotResponse AddImage(string path) => AddMedia(EBotMediaType.Image, path);

        /// <summary> Голосовое: путь от папки Assets ("Voices/voice_1.ogg") или абсолютный путь </summary>
        public BotResponse AddVoice(string path) => AddMedia(EBotMediaType.Voice, path);

        private BotResponse AddMedia(EBotMediaType type, string path)
        {
            var source = BotAssets.Resolve(path);

            if (!BotAssets.IsUrl(source) && !File.Exists(source))
            {
                Log.Warning("[BotResponse] media file not found: {Path}", source);
                return this;
            }

            Media.Add(new BotMedia { Type = type, Source = source });
            return this;
        }

        public BotResponse Reset()
        {
            NotifySlot = null;
            Text = "";
            Media.Clear();
            Rows.Clear();
            return this;
        }

        public BotResponse Alert(string text, string buttonText = "Ok", string? action = null)
        {
            Reset();
            Text = text;
            AddButton(buttonText, action);
            return this;
        }

        public BotOutgoingMessage ToOutgoing() => new()
        {
            Text = Text,
            Media = Media.ToList(),
            Keyboard = new BotKeyboard { Rows = Rows.Where(r => r.Count > 0).Select(r => r.ToList()).ToList() },
        };

        /// <summary> текст кнопки -> action, для резолва нажатий в ТГ </summary>
        public string BuildKeyboardMapJson()
        {
            var map = new Dictionary<string, string>();
            foreach (var b in Rows.SelectMany(r => r))
            {
                map.TryAdd(b.Text, b.Command);
            }
            return JsonSerializer.Serialize(map);
        }

        public static Dictionary<string, string> ParseKeyboardMap(string? json)
        {
            if (string.IsNullOrWhiteSpace(json)) return new();
            try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(); }
            catch { return new(); }
        }
    }

    public readonly struct BotButtonRef(bool isClicked)
    {
        /// <summary> Нажата ли эта кнопка </summary>
        public bool Is { get; } = isClicked;
    }

    /// <summary> Сериализация контекста рума </summary>
    public static class RoomData
    {
        private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true };

        public static string Serialize(object data) => JsonSerializer.Serialize(data, data.GetType(), Options);

        public static T? Deserialize<T>(string? json) where T : class
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            try { return JsonSerializer.Deserialize<T>(json, Options); }
            catch { return null; }
        }
    }
}
