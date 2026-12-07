using CoreBotEngine.Ai;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;
using CoreBotEngine.Messengers.Telegram;
using CoreBotEngine.Messengers.Vk;
using CoreBotEngine.Payments;
using CoreBotEngine.Payments.Tinkoff;
using CoreBotEngine.Payments.VkDonut;
using CoreBotEngine.TimedActions;

namespace CoreBotEngine.Configs
{
    /// <summary>
    /// Секция "Bot" в appsettings. Всё перекрывается из .env через docker compose:
    /// Bot__Telegram__Token, Bot__Vk__Token, Bot__Admins__Telegram__0 и т.д.
    /// </summary>
    public class BotEngineSettings
    {
        public TelegramSettings Telegram { get; set; } = new();

        public VkSettings Vk { get; set; } = new();

        public BotAdminsSettings Admins { get; set; } = new();

        /// <summary> Платные тарифы бота. Бесплатный тариф ("free") есть всегда и сюда не пишется </summary>
        public List<TariffConfig> Tariffs { get; set; } = new();

        public PaymentsSettings Payments { get; set; } = new();

        /// <summary> LLM через proxyapi.ru </summary>
        public AiSettings Ai { get; set; } = new();

        /// <summary> Модерация публичного контента (имена, логины, тексты) </summary>
        public ModerationSettings Moderation { get; set; } = new();

        /// <summary> Профиль игрока: смена публичного имени и логина </summary>
        public ProfileSettings Profile { get; set; } = new();

        /// <summary> Notify-сообщения: когда править последнее, а когда слать новое </summary>
        public NotifySettings Notify { get; set; } = new();

        /// <summary> Действия по таймеру: частота и лимит обновлений прогресса </summary>
        public TimedActionsSettings TimedActions { get; set; } = new();

        /// <summary> Напоминание о боте тем, кто давно не заходил </summary>
        public ReminderSettings Reminder { get; set; } = new();

        /// <summary> Выбор локального времени игрока (LocalTimeRoom) </summary>
        public LocalTimeSettings LocalTime { get; set; } = new();

        /// <summary> Короткий кэш данных игрока в памяти (юзер, подписка, сейв) </summary>
        public CoreBotEngine.Engine.BotCacheSettings Cache { get; set; } = new();

        /// <summary> Куда класть собранные картинки (ImageComposer). Пусто — {папка приложения}/Cache/Composed </summary>
        public string ImageCacheDir { get; set; } = "";

        /// <summary>
        /// Что бот пишет, когда его добавили в групповой чат (и на /start в чате).
        /// {link} — ссылка на личку с ботом. Env: Bot__GroupGreeting ("\n" — перенос строки). Пусто — молчит.
        /// </summary>
        public string GroupGreeting { get; set; } = "";

        /// <summary> Часовой пояс для статистики и дат в сообщениях (Новосибирск = 7) </summary>
        public int UtcOffsetHours { get; set; } = 7;

        /// <summary> Защита от зацикливания SetRoom/SetStep </summary>
        public int MaxRedirects { get; set; } = 10;
    }

    public class BotAdminsSettings
    {
        /// <summary> id пользователей ТГ (from.id) </summary>
        public List<string> Telegram { get; set; } = new();

        /// <summary> id пользователей ВК (from_id) </summary>
        public List<string> Vk { get; set; } = new();

        /// <summary> Писать админам "✅ Бот запущен" при старте: в ТГ, а если там не доставлено — в ВК </summary>
        public bool NotifyOnStart { get; set; } = true;

        public bool IsAdmin(EMessenger messenger, string externalUserId)
        {
            var list = messenger == EMessenger.Telegram ? Telegram : Vk;
            return list.Any(x => x.Trim() == externalUserId);
        }
    }

    /// <summary> Секция Bot:Profile. Лимиты считаются по локальным суткам бота (UtcOffsetHours) </summary>
    public class ProfileSettings
    {
        /// <summary> Можно ли менять публичное имя </summary>
        public bool PublicNameChangeEnabled { get; set; } = true;

        /// <summary> Сколько раз в сутки можно менять имя </summary>
        public int PublicNameChangesPerDay { get; set; } = 1;

        public int PublicNameMinLength { get; set; } = 2;
        public int PublicNameMaxLength { get; set; } = 20;

        /// <summary> Можно ли менять логин (в "⚙️ Аккаунт") </summary>
        public bool LoginChangeEnabled { get; set; } = false;

        /// <summary> Сколько раз в сутки можно менять логин </summary>
        public int LoginChangesPerDay { get; set; } = 1;

        public int LoginMinLength { get; set; } = 3;
        public int LoginMaxLength { get; set; } = 20;
    }

    public class PaymentsSettings
    {
        /// <summary> Тестовая платёжка (TestPaymentRoom). Выключить, когда подключишь реальные </summary>
        public bool TestEnabled { get; set; } = true;

        /// <summary> Эквайринг Т-Банка (demo / prod) </summary>
        public TinkoffSettings Tinkoff { get; set; } = new();

        /// <summary> VK Донат: регулярная поддержка и разовые донаты (только ВК) </summary>
        public VkDonutSettings VkDonut { get; set; } = new();
    }

    /// <summary>
    /// Секция Bot:Reminder — одно напоминание о боте, если юзер не заходил InactiveMinutes.
    /// Шлётся один раз за период неактивности: зашёл в бота и снова пропал — напомним снова.
    /// </summary>
    public class ReminderSettings
    {
        public bool Enabled { get; set; } = true;

        /// <summary> Сколько минут без активности до напоминания. 5760 = 4 дня </summary>
        public int InactiveMinutes { get; set; } = 5760;

        /// <summary> Текст. Env: Bot__Reminder__Text ("\n" — перенос строки). Пусто — не шлём </summary>
        public string Text { get; set; } = "👋 Давно не виделись! Загляни в бота: /start";

        /// <summary> Как часто искать, кому напомнить, секунд </summary>
        public int CheckIntervalSeconds { get; set; } = 300;

        public bool IsActive => Enabled && InactiveMinutes > 0 && !string.IsNullOrWhiteSpace(Text);
    }

    /// <summary> Секция Bot:LocalTime — экран "🕐 Сколько у вас сейчас времени?" (LocalTimeRoom) </summary>
    public class LocalTimeSettings
    {
        /// <summary>
        /// Пояса на первом экране, часы от UTC. Пусто — России: 2 (Калининград) … 12 (Камчатка).
        /// Остальные пояса мира — на шаге "🌍 Другое время"
        /// </summary>
        public List<int> MainOffsetsHours { get; set; } = new();

        /// <summary> Кнопок времени в ряду </summary>
        public int ButtonsInRow { get; set; } = 4;

        /// <summary> Кнопка "🕐 Часовой пояс" в "⚙️ Аккаунт" </summary>
        public bool ShowInAccount { get; set; } = true;

        public static readonly int[] RussiaOffsetsHours = [2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12];

        /// <summary> Пояса первого экрана в минутах </summary>
        public IReadOnlyList<int> MainOffsetsMinutes =>
            (MainOffsetsHours.Count > 0 ? MainOffsetsHours : RussiaOffsetsHours.ToList())
            .Select(h => h * 60)
            .Where(CoreBotEngine.Commons.BotTime.IsValidOffset)
            .Distinct()
            .OrderBy(x => x)
            .ToList();
    }
}
