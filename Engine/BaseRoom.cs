using CoreBotEngine.Commons;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;
using CoreBotEngine.Payments;
using CoreBotEngine.Rooms;
using CoreBotEngine.Saves;
using CoreBotEngine.TimedActions;

namespace CoreBotEngine.Engine
{
    /// <summary> Глобальные action'ы — работают из любого рума </summary>
    public static class BotActions
    {
        public const string Home = "core.home";
        public const string Buy = "core.buy";
        public const string Subscription = "core.subscription";
        public const string Admin = "core.admin";
        public const string Account = "core.account";

        /// <summary> "🕐 Сколько у вас сейчас времени?" (LocalTimeRoom). Команда /time </summary>
        public const string LocalTime = "core.time";

        /// <summary> Экран действий по таймеру (TimedActionRoom). Команда /timers </summary>
        public const string TimedActions = "core.timed";
    }

    /// <summary>
    /// Рум — логический блок/страница бота. Возвращает текст и кнопки.
    /// Кнопки в стиле immediate mode:
    ///     if (AddButton("Назад").Is) return await GoHome();
    /// Рум создаётся на каждое сообщение через DI — в конструктор можно инжектить репозитории и сервисы.
    /// </summary>
    public abstract class BaseRoom
    {
        public BotSession Session { get; internal set; } = null!;

        protected BotRequest Request => Session.Request;
        protected BotResponse Response => Session.Response;
        protected BotUserModel User => Session.User;

        /// <summary> action нажатой кнопки ("" если текст) </summary>
        protected string Action => Request.Action;

        /// <summary> Свободный текст юзера ("" если нажата кнопка) </summary>
        protected string Text => Request.Text;

        protected int Step => User.RoomStep;
        protected EMessenger Messenger => User.Messenger;
        protected bool IsAdmin => Session.IsAdmin;
        protected bool IsNewUser => Session.IsNewUser;
        protected CancellationToken Ct => Session.CancellationToken;

        #region Подписка

        /// <summary> Активная подписка или null </summary>
        protected SubscriptionModel? Subscription => Session.Subscription;

        /// <summary> Уровень подписки: None, Plan1, Plan2, Plan3 </summary>
        protected ESubscriptionPlan Plan => Session.Plan;

        /// <summary>
        /// Подписка не ниже уровня: HasPlan(ESubscriptionPlan.Plan2) — true для Plan2 и Plan3.
        ///     if (!HasPlan(ESubscriptionPlan.Plan2)) return await Paywall(ESubscriptionPlan.Plan2);
        /// </summary>
        protected bool HasPlan(ESubscriptionPlan min) => Session.Plan >= min;

        /// <summary> Оплачен ли любой платный тариф (Plan &gt; None) </summary>
        protected bool IsPaid => Session.Plan > ESubscriptionPlan.None;

        /// <summary> Ключ текущего тарифа, "free" если не оплачено </summary>
        protected string TariffKey => Session.Subscription?.TariffKey ?? TariffCatalog.FreeKey;

        protected string TariffTitle => Session.Tariffs.Title(TariffKey);

        /// <summary> Название уровня для текстов: PlanTitle(ESubscriptionPlan.Plan2) -> "VIP" </summary>
        protected string PlanTitle(ESubscriptionPlan plan) => Session.Tariffs.Title(plan);

        /// <summary> HasTariff("pro", "vip") — у юзера один из этих тарифов. Для уровней лучше HasPlan </summary>
        protected bool HasTariff(params string[] keys) =>
            keys.Any(k => string.Equals(k, TariffKey, StringComparison.OrdinalIgnoreCase));

        /// <summary> Перечитать подписку из БД, мимо кэша (после оплаты/отмены) </summary>
        protected async Task ReloadSubscriptionAsync()
        {
            Session.Subscription = await Session.Engine.Subscriptions.GetActiveFreshAsync(User.Id, Ct);
        }

        /// <summary>
        /// Экран "доступно по подписке" с кнопками "Оформить" и "На главную".
        ///     if (!IsPaid) return await Paywall();
        /// </summary>
        protected async Task<BotResponse> Paywall(string? text = null)
        {
            await TrackAsync(BotEvents.PaywallShown);

            Response.Reset();
            Response.Text = (text ?? "🔒 Этот раздел доступен по подписке.") + "\n\nВаш тариф: " + TariffTitle;
            AddButton("💎 Оформить подписку", BotActions.Buy);
            AddButton("🏠 На главную", BotActions.Home);
            return Response;
        }

        /// <summary>
        /// Paywall для уровня: без текста напишет "🔒 Доступно с тарифа VIP".
        ///     if (!HasPlan(ESubscriptionPlan.Plan2)) return await Paywall(ESubscriptionPlan.Plan2);
        /// </summary>
        protected Task<BotResponse> Paywall(ESubscriptionPlan required, string? text = null)
        {
            var title = PlanTitle(required);
            var higher = Session.Tariffs.All.Any(x => x.Plan > required);
            return Paywall(text ?? $"🔒 Доступно с тарифа {title}{(higher ? " и выше" : "")}.");
        }

        #endregion

        #region Кэш игрока

        /// <summary>
        /// Сбросить кэш текущего игрока (юзер, подписка, сейв) — следующее сообщение загрузит всё из БД.
        /// Нужно, если данные игрока поменяли мимо EF: SQL, ExecuteUpdate, Directus, другой сервис.
        /// Изменения через репозитории/сейвы попадают в кэш сами — там вызывать не надо.
        /// Текущий запрос не перечитывается: подписку — ReloadSubscriptionAsync().
        /// </summary>
        protected void CleanPlayerCache() => Session.Engine.PlayerCache.Clean(User.Id);

        /// <summary> Сбросить кэш другого игрока (bot_users.id) </summary>
        protected void CleanPlayerCache(long botUserId) => Session.Engine.PlayerCache.Clean(botUserId);

        #endregion

        /// <summary> Событие для воронки в админке. Пишется один раз на юзера </summary>
        protected Task TrackAsync(string eventKey) => Session.Engine.Events.TrackOnceAsync(User.Id, eventKey);

        public abstract Task<BotResponse> HandleAsync();

        /// <summary> Вызывается движком перед HandleAsync (BaseRoom&lt;TSave&gt; грузит тут сейв) </summary>
        internal virtual Task InitAsync() => Task.CompletedTask;

        /// <summary> В рум только что перешли (SetRoom/SetStep/GoHome), а не пришло сообщение изнутри него </summary>
        protected bool JustEntered => Request.RedirectsCount > 0;

        #region Сейв игрока

        /// <summary>
        /// Сейв текущего юзера. Меняй поля как хочешь — движок сохранит после ответа рума.
        /// Удобнее наследовать рум от BaseRoom&lt;PlayerSaveContract&gt; и писать Save.Coins += 10.
        /// </summary>
        protected Task<TSave> GetSaveAsync<TSave>() where TSave : BasePlayerSaveContract, new()
            => Session.Engine.Saves.GetAsync<TSave>(User.Id);

        /// <summary> Сохранить сейв прямо сейчас (обычно не нужно — движок сохраняет сам) </summary>
        protected Task FlushSaveAsync() => Session.Engine.Saves.FlushAsync();

        #endregion

        #region Ответ

        protected BotButtonRef AddButton(string text, string? action = null) => Response.AddButton(text, action);

        protected void AddLine() => Response.AddLine();

        protected void SetText(string text) => Response.Text = text;

        protected void AddText(string text) => Response.AddText(text);

        /// <summary> Картинка: путь от папки Assets бота ("Images/demo1.jpg"), абсолютный путь или ссылка </summary>
        protected void AddImage(string path) => Response.AddImage(path);

        /// <summary> Голосовое: путь от папки Assets бота ("Voices/voice_1.ogg"). Формат — .ogg (Opus) </summary>
        protected void AddVoice(string path) => Response.AddVoice(path);

        /// <summary> Общие кнопки меню движка: подписка, админка (для админов). Нажатия обрабатывает движок </summary>
        /// <summary>
        /// Отправить сообщение сразу, не дожидаясь ответа рума (например "⏳ Думаю..." перед долгим запросом к AI).
        /// Клавиатуру не трогает.
        /// </summary>
        protected async Task SendNowAsync(string text)
        {
            try
            {
                await Session.Client.SendAsync(User.ChatId, new BotOutgoingMessage { Text = text }, Ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("[Room] SendNow failed: {Err}", ex.Message);
            }
        }

        /// <summary>
        /// Notify-сообщение: отредактировать последнее notify-сообщение юзера в слоте, а если его нет или оно давнее —
        /// отправить новое. Клавиатуру не трогает. Чтобы ответ рума сам стал notify-сообщением — Response.AsNotify(slot).
        /// </summary>
        protected Task<bool> NotifyAsync(string text, string slot = NotifySlots.Main)
            => Session.Engine.Sender.NotifyAsync(User, text, slot, Ct);

        protected void AddCoreMenuButtons()
        {
            AddLine();
            AddButton("💳 Подписка", BotActions.Subscription);
            AddButton("⚙️ Аккаунт", BotActions.Account);
            if (IsAdmin) AddButton("🛠 Админка", BotActions.Admin);
        }

        #endregion

        #region Навигация

        protected Task<BotResponse> SetRoom<TRoom>(int step = 0, object? data = null, string? notice = null) where TRoom : BaseRoom
            => SetRoom(typeof(TRoom).Name, step, data, notice);

        protected Task<BotResponse> SetRoom<TRoom>(Enum step, object? data = null, string? notice = null) where TRoom : BaseRoom
            => SetRoom(typeof(TRoom).Name, Convert.ToInt32(step), data, notice);

        protected Task<BotResponse> SetRoom(Type roomType, int step = 0, object? data = null, string? notice = null)
            => SetRoom(roomType.Name, step, data, notice);

        /// <summary> Перейти в рум. data — контекст для нового рума (GetData&lt;T&gt;() там) </summary>
        protected Task<BotResponse> SetRoom(string roomName, int step = 0, object? data = null, string? notice = null)
            => Session.Engine.RedirectAsync(Session, roomName, step, data == null ? null : RoomData.Serialize(data), keepData: false, notice);

        /// <summary> Перейти в рум с уже сериализованным контекстом (RoomData.Serialize) </summary>
        protected Task<BotResponse> SetRoomRaw(string roomName, int step, string? dataJson, string? notice = null)
            => Session.Engine.RedirectAsync(Session, roomName, step, dataJson, keepData: false, notice);

        /// <summary> Перейти на шаг текущего рума. Контекст рума сохраняется </summary>
        protected Task<BotResponse> SetStep(int step, string? notice = null)
            => Session.Engine.RedirectAsync(Session, User.Room, step, null, keepData: true, notice);

        /// <summary> Перерисовать текущий шаг (например, с уведомлением сверху) </summary>
        protected Task<BotResponse> Refresh(string? notice = null) => SetStep(Step, notice);

        /// <summary> На главную (HomeRoom бота) </summary>
        protected Task<BotResponse> GoHome(string? notice = null)
            => Session.Engine.RedirectAsync(Session, Session.Engine.HomeRoomName, 0, null, keepData: false, notice);

        #endregion

        #region Действия по таймеру

        /// <summary>
        /// Запустить действие по таймеру и показать экран ожидания (TimedActionRoom) с прогрессом и кнопкой "🔄 Обновить".
        /// В конце юзера переведут в request.ResultRoom, request.Data придёт туда через GetData&lt;T&gt;().
        ///   return await StartTimedAction(new TimedActionRequest { Key = "chest.open", Title = "📦 Открываем ящик",
        ///       Duration = TimeSpan.FromSeconds(7), Data = reward }.ResultIn&lt;ChestRewardRoom&gt;());
        /// Если такое действие (Key) уже идёт — новое не создаётся, просто откроется экран текущего.
        /// </summary>
        protected async Task<BotResponse> StartTimedAction(TimedActionRequest request)
        {
            var action = await Session.Engine.TimedActions.StartAsync(User.Id, request, Ct);
            return await OpenTimedAction(action);
        }

        /// <summary> Показать экран ожидания конкретного действия </summary>
        protected Task<BotResponse> OpenTimedAction(TimedActionModel action)
            => SetRoom(nameof(TimedActionRoom), 0, new TimedActionRoomData { ActionId = action.Id });

        /// <summary> Открытое действие юзера с таким ключом (идёт или ждёт, когда заберут) или null </summary>
        protected Task<TimedActionModel?> GetTimedActionAsync(string key)
            => Session.Engine.TimedActions.FindOpenByKeyAsync(User.Id, key, Ct);

        /// <summary> Кнопка "⏳ 5 с" / "✅ Готово", если у юзера есть открытые действия по таймеру (например, на главной) </summary>
        protected async Task AddTimedActionsButtonAsync()
        {
            var list = await Session.Engine.TimedActions.GetOpenAsync(User.Id, Ct);
            if (list.Count == 0) return;

            var now = DateTime.UtcNow;
            var ready = list.Count(x => x.Status == ETimedActionStatus.Ready || x.EndsAt <= now);

            var text = ready > 0
                ? "✅ Готово" + (ready > 1 ? $" ({ready})" : "")
                : "⏳ " + BotFormat.Duration(list.Min(x => x.EndsAt) - now);

            AddButton(text, BotActions.TimedActions);
        }

        #endregion

        #region Контекст рума

        protected T GetData<T>() where T : class, new() => RoomData.Deserialize<T>(User.RoomDataJson) ?? new T();

        protected void SetData(object data) => User.RoomDataJson = RoomData.Serialize(data);

        #endregion

        protected static string FormatDate(DateTime utc) => BotTime.FormatDate(utc);
        protected static string FormatDateTime(DateTime utc) => BotTime.Format(utc);

        #region Локальное время игрока

        /// <summary> Игрок указал своё время (иначе везде время бота, Bot:UtcOffsetHours) </summary>
        protected bool HasLocalTime => User.UtcOffsetMinutes.HasValue;

        /// <summary> Сдвиг игрока от UTC в минутах (или бота по умолчанию) </summary>
        protected int UserOffsetMinutes => User.UtcOffsetMinutes ?? BotTime.DefaultOffsetMinutes;

        /// <summary> Сейчас на часах игрока </summary>
        protected DateTime UserNow => BotTime.LocalNowFor(User.UtcOffsetMinutes);

        /// <summary> Сегодня у игрока — для дневных лимитов и наград по его часам </summary>
        protected DateOnly UserToday => DateOnly.FromDateTime(UserNow);

        /// <summary> UTC из БД -> "14:05" по часам игрока </summary>
        protected string FormatUserTime(DateTime utc) => BotTime.FormatTime(BotTime.ToLocal(utc, User.UtcOffsetMinutes));

        /// <summary> UTC из БД -> "06.12.2026 14:05" по часам игрока </summary>
        protected string FormatUserDateTime(DateTime utc) =>
            BotTime.ToLocal(utc, User.UtcOffsetMinutes).ToString("dd.MM.yyyy HH:mm", System.Globalization.CultureInfo.InvariantCulture);

        /// <summary>
        /// Открыть "🕐 Сколько у вас сейчас времени?". После выбора (или "Назад") игрок вернётся сюда же — тот же рум, шаг и контекст.
        ///   if (AddButton("🕐 Часовой пояс", "time").Is) return await OpenLocalTime();
        /// </summary>
        protected Task<BotResponse> OpenLocalTime(string? notice = null) => OpenLocalTime(Step, notice);

        /// <summary>
        /// То же, но вернуться на другой шаг этого рума (например, онбординг: спросили время -> следующий шаг).
        ///   return await OpenLocalTime((int)OnboardingSteps.explain, "Подскажи, сколько у тебя времени");
        /// </summary>
        protected Task<BotResponse> OpenLocalTime(int returnStep, string? notice = null)
            => SetRoom(nameof(LocalTimeRoom), 0, new LocalTimeRoomData
            {
                ReturnRoom = User.Room,
                ReturnStep = returnStep,
                ReturnDataJson = User.RoomDataJson,
            }, notice);

        #endregion
    }

    /// <summary> Рум с шагами-енамом: StepIs(HomeSteps.main), SetStep(HomeSteps.shop) </summary>
    public abstract class BaseRoomEnum<TStep> : BaseRoom
        where TStep : struct, Enum
    {
        protected TStep CurrentStep => (TStep)Enum.ToObject(typeof(TStep), Step);

        protected bool StepIs(TStep step) => Convert.ToInt32(step) == Step;

        protected Task<BotResponse> SetStep(TStep step, string? notice = null) => SetStep(Convert.ToInt32(step), notice);
    }

    /// <summary>
    /// Рум с сейвом игрока: Save загружен до HandleAsync и сохранится после.
    ///   public class ShopRoom : BaseRoom&lt;PlayerSaveContract&gt; { ... Save.Coins -= 100; ... }
    /// </summary>
    public abstract class BaseRoom<TSave> : BaseRoom
        where TSave : BasePlayerSaveContract, new()
    {
        protected TSave Save { get; private set; } = null!;

        internal override async Task InitAsync()
        {
            Save = await GetSaveAsync<TSave>();
        }
    }

    /// <summary> Рум с шагами-енамом и сейвом игрока </summary>
    public abstract class BaseRoomEnum<TStep, TSave> : BaseRoom<TSave>
        where TStep : struct, Enum
        where TSave : BasePlayerSaveContract, new()
    {
        protected TStep CurrentStep => (TStep)Enum.ToObject(typeof(TStep), Step);

        protected bool StepIs(TStep step) => Convert.ToInt32(step) == Step;

        protected Task<BotResponse> SetStep(TStep step, string? notice = null) => SetStep(Convert.ToInt32(step), notice);
    }
}
