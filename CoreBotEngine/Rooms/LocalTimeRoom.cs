using CoreBotEngine.Commons;
using CoreBotEngine.Configs;
using CoreBotEngine.Engine;

namespace CoreBotEngine.Rooms
{
    public enum LocalTimeSteps
    {
        main = 0,  // пояса из Bot:LocalTime:MainOffsetsHours (по умолчанию России)
        other = 1, // остальные пояса мира
    }

    /// <summary> Куда вернуться после выбора времени. Заполняет BaseRoom.OpenLocalTime() </summary>
    public class LocalTimeRoomData
    {
        public string? ReturnRoom { get; set; }
        public int ReturnStep { get; set; }
        public string? ReturnDataJson { get; set; }
    }

    /// <summary>
    /// "🕐 Который у вас сейчас час?" — выбор локального времени игрока без слов "часовой пояс":
    /// кнопки — текущий час в каждом поясе (12, 13, 14…), игрок жмёт тот, что у него на часах.
    /// Можно написать час сообщением ("14", "14 ч") — сдвиг посчитается сам. Не час — ошибка (WrongInput).
    /// Результат — bot_users.UtcOffsetMinutes. После выбора возвращает туда, откуда открыли.
    ///
    /// Открыть из рума: return await OpenLocalTime(); глобально — /time или кнопка с BotActions.LocalTime.
    /// Тексты поменять — переопредели рум в боте классом с тем же именем (или наследником и override свойств).
    /// </summary>
    public class LocalTimeRoom(LocalTimeSettings settings) : BaseRoomEnum<LocalTimeSteps>
    {
        /// <summary> action кнопки времени: "core.tz:420" </summary>
        public const string OffsetActionPrefix = "core.tz:";

        /// <summary> Пояса шага "🌍 Другое время" (кроме тех, что на первом экране) </summary>
        public static readonly int[] WorldOffsetsMinutes = BuildWorldOffsets();

        protected virtual string Question => "🕐 Который у вас сейчас час?";

        protected virtual string Hint =>
            "Нажмите кнопку с часом, который сейчас на ваших часах.\n"
            + "Или напишите его числом, например 14.";

        protected virtual string OtherHint =>
            "Остальные часовые пояса. Нажмите час, который сейчас у вас.\n"
            + "Или напишите его числом, например 14.";

        /// <summary> Написали не час </summary>
        protected virtual string WrongInput => "❌ Это не похоже на час. Напишите только число от 0 до 23, например 14 — или нажмите кнопку.";

        /// <summary> "✅ Запомнил: у вас сейчас 14:25 (GMT+7)" </summary>
        protected virtual string SavedNotice(int offsetMinutes) =>
            $"✅ Запомнил: у вас сейчас {BotTime.FormatTime(BotTime.LocalNowFor(offsetMinutes))} ({BotTime.FormatOffset(offsetMinutes)})";

        /// <summary> Строка "Сейчас выбрано: …" (пусто — не показывать) </summary>
        protected virtual string CurrentNotice(int offsetMinutes) =>
            $"Сейчас выбрано: {BotTime.FormatTime(BotTime.LocalNowFor(offsetMinutes))} ({BotTime.FormatOffset(offsetMinutes)})";

        public override async Task<BotResponse> HandleAsync()
        {
            // нажали кнопку со временем
            if (Action.StartsWith(OffsetActionPrefix, StringComparison.Ordinal)
                && int.TryParse(Action[OffsetActionPrefix.Length..], out var picked)
                && BotTime.IsValidOffset(picked))
            {
                return await SaveAsync(picked);
            }

            // написали час сообщением — только похожее на час (0..23)
            if (!string.IsNullOrWhiteSpace(Text))
            {
                var typed = BotTime.OffsetFromLocalHour(Text);
                if (typed == null) return await Refresh(WrongInput);
                return await SaveAsync(typed.Value);
            }

            return CurrentStep == LocalTimeSteps.other ? await Other() : await Main();
        }

        private async Task<BotResponse> Main()
        {
            SetText(Question + "\n\n" + Hint + CurrentLine());

            AddOffsetButtons(settings.MainOffsetsMinutes, withZone: false);

            AddLine();
            if (AddButton("🌍 Другое время", "other").Is) return await SetStep(LocalTimeSteps.other);
            if (AddButton("⬅️ Назад", "back").Is) return await ReturnAsync(null);

            return Response;
        }

        private async Task<BotResponse> Other()
        {
            SetText(Question + "\n\n" + OtherHint + CurrentLine());

            var main = settings.MainOffsetsMinutes;
            AddOffsetButtons(WorldOffsetsMinutes.Where(x => !main.Contains(x)).ToList(), withZone: true);

            AddLine();
            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(LocalTimeSteps.main);

            return Response;
        }

        private string CurrentLine()
        {
            if (User.UtcOffsetMinutes is not { } cur) return "";
            var line = CurrentNotice(cur);
            return string.IsNullOrWhiteSpace(line) ? "" : "\n\n" + line;
        }

        private void AddOffsetButtons(IReadOnlyList<int> offsets, bool withZone)
        {
            var inRow = Math.Clamp(settings.ButtonsInRow, 1, 5);

            for (var i = 0; i < offsets.Count; i++)
            {
                if (i > 0 && i % inRow == 0) AddLine();

                var off = offsets[i];
                var label = HourIn(off) + (withZone ? $" ({BotTime.FormatOffset(off)})" : "");
                if (User.UtcOffsetMinutes == off) label = "✅ " + label;

                // нажатие ловим в HandleAsync по action, до отрисовки
                AddButton(label, OffsetActionPrefix + off);
            }
        }

        /// <summary> Текущий час в поясе для кнопки: "14" (минуты не показываем — они у всех почти одинаковые и смущают) </summary>
        private static string HourIn(int offsetMinutes) => BotTime.LocalNowFor(offsetMinutes).Hour.ToString();

        private async Task<BotResponse> SaveAsync(int offsetMinutes)
        {
            User.UtcOffsetMinutes = offsetMinutes; // сохранит движок после ответа
            await OnSavedAsync(offsetMinutes);
            return await ReturnAsync(SavedNotice(offsetMinutes));
        }

        /// <summary> Хук для наследника: время выбрано (например, пересчитать расписание напоминаний) </summary>
        protected virtual Task OnSavedAsync(int offsetMinutes) => Task.CompletedTask;

        private Task<BotResponse> ReturnAsync(string? notice)
        {
            var data = GetData<LocalTimeRoomData>();
            if (string.IsNullOrEmpty(data.ReturnRoom) || data.ReturnRoom == nameof(LocalTimeRoom)) return GoHome(notice);
            return SetRoomRaw(data.ReturnRoom, data.ReturnStep, data.ReturnDataJson, notice);
        }

        private static int[] BuildWorldOffsets()
        {
            var list = new List<int>();
            for (var h = -12; h <= 14; h++) list.Add(h * 60);

            // пояса с получасом/четвертью: Ньюфаундленд, Иран, Афганистан, Индия, Непал, Мьянма, Аделаида
            list.AddRange([-210, 210, 270, 330, 345, 390, 570]);

            return list.Distinct().OrderBy(x => x).ToArray();
        }
    }
}
