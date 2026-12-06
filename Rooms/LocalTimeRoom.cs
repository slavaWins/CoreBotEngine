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
    /// "🕐 Сколько у вас сейчас времени?" — выбор локального времени игрока без слов "часовой пояс":
    /// кнопки показывают текущее время в каждом поясе (12:25, 13:25…), игрок жмёт то, что у него на часах.
    /// Можно написать время сообщением ("14:05") — сдвиг посчитается сам.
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

        protected virtual string Question => "🕐 Сколько у вас сейчас времени?";

        protected virtual string Hint =>
            "Нажмите кнопку с тем временем, что сейчас на ваших часах.\n"
            + "Или напишите его сообщением, например 14:05.";

        protected virtual string OtherHint =>
            "Остальные часовые пояса. Нажмите время, которое сейчас у вас.\n"
            + "Или напишите его сообщением, например 14:05.";

        public override async Task<BotResponse> HandleAsync()
        {
            // нажали кнопку со временем
            if (Action.StartsWith(OffsetActionPrefix, StringComparison.Ordinal)
                && int.TryParse(Action[OffsetActionPrefix.Length..], out var picked)
                && BotTime.IsValidOffset(picked))
            {
                return await SaveAsync(picked);
            }

            // написали время сообщением
            if (!string.IsNullOrWhiteSpace(Text))
            {
                var typed = BotTime.OffsetFromLocalTime(Text);
                if (typed == null) return await Refresh("❌ Не понял время. Напишите как на часах, например 14:05");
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
            return $"\n\nСейчас выбрано: {TimeIn(cur)} ({BotTime.FormatOffset(cur)})";
        }

        private void AddOffsetButtons(IReadOnlyList<int> offsets, bool withZone)
        {
            var inRow = Math.Clamp(settings.ButtonsInRow, 1, 5);

            for (var i = 0; i < offsets.Count; i++)
            {
                if (i > 0 && i % inRow == 0) AddLine();

                var off = offsets[i];
                var label = TimeIn(off) + (withZone ? $" ({BotTime.FormatOffset(off)})" : "");
                if (User.UtcOffsetMinutes == off) label = "✅ " + label;

                // нажатие ловим в HandleAsync по action, до отрисовки
                AddButton(label, OffsetActionPrefix + off);
            }
        }

        private static string TimeIn(int offsetMinutes) => BotTime.FormatTime(BotTime.LocalNowFor(offsetMinutes));

        private async Task<BotResponse> SaveAsync(int offsetMinutes)
        {
            User.UtcOffsetMinutes = offsetMinutes; // сохранит движок после ответа
            await OnSavedAsync(offsetMinutes);
            return await ReturnAsync($"✅ Запомнил: у вас сейчас {TimeIn(offsetMinutes)} ({BotTime.FormatOffset(offsetMinutes)})");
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
