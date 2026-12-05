namespace CoreBotEngine.Payments.Tinkoff
{
    /// <summary>
    /// Секция Bot:Payments:Tinkoff — интернет-эквайринг Т-Банка (API v2).
    /// Mode = "demo" — платежи через DEMO-терминал (тестовые карты, деньги не списываются), "prod" — боевой терминал.
    /// Env: Bot__Payments__Tinkoff__Mode, Bot__Payments__Tinkoff__Prod__TerminalKey, Bot__Payments__Tinkoff__Prod__Password
    /// </summary>
    public class TinkoffSettings
    {
        public bool Enabled { get; set; } = false;

        /// <summary> demo | prod </summary>
        public string Mode { get; set; } = "demo";

        /// <summary> DEMO-терминал из ЛК Т-Бизнеса (ключ заканчивается на DEMO) </summary>
        public TinkoffTerminal Demo { get; set; } = new();

        /// <summary> Боевой терминал </summary>
        public TinkoffTerminal Prod { get; set; } = new();

        public string ApiUrl { get; set; } = "https://securepay.tinkoff.ru/v2/";

        /// <summary> Текст кнопки способа оплаты. В demo к нему добавляется " (демо)" </summary>
        public string Title { get; set; } = "💳 Банковская карта / СБП";

        /// <summary>
        /// Папка с сертификатами Минцифры (Russian Trusted Root/Sub CA) — без них .NET не доверяет securepay.tinkoff.ru.
        /// Пусто — {папка приложения}/Certs/Tinkoff (кладутся туда из CoreBotEngine/Certs/Tinkoff при сборке)
        /// </summary>
        public string CertsDir { get; set; } = "";

        /// <summary> Как часто фоновый воркер спрашивает у банка статус неоплаченных платежей (вебхуков нет — бот закрыт снаружи) </summary>
        public int CheckIntervalSeconds { get; set; } = 15;

        /// <summary> Сколько живёт ссылка на оплату (RedirectDueDate). Потом банк переводит платёж в DEADLINE_EXPIRED </summary>
        public int PaymentLifetimeMinutes { get; set; } = 15;

        /// <summary>
        /// Куда платёжная форма отправит юзера после оплаты — и при успехе, и при ошибке (например страница "вернитесь в бота").
        /// Пусто — банк возьмёт страницы из настроек терминала в ЛК Т-Бизнеса (обычно там сайт магазина).
        /// </summary>
        public string ReturnUrl { get; set; } = "";

        /// <summary> Отдельная страница успеха. Пусто — ReturnUrl </summary>
        public string SuccessUrl { get; set; } = "";

        /// <summary> Отдельная страница ошибки. Пусто — ReturnUrl </summary>
        public string FailUrl { get; set; } = "";

        /// <summary> Префикс OrderId — чтобы платежи разных ботов на одном терминале не пересекались </summary>
        public string OrderPrefix { get; set; } = "bot";

        /// <summary> Чек 54-ФЗ (Receipt). Нужен, если касса на терминале требует чек </summary>
        public TinkoffReceiptSettings Receipt { get; set; } = new();

        public bool IsDemo => !string.Equals(Mode?.Trim(), "prod", StringComparison.OrdinalIgnoreCase);

        /// <summary> Терминал текущего режима </summary>
        public TinkoffTerminal Terminal => IsDemo ? Demo : Prod;

        public bool IsConfigured => Enabled
            && !string.IsNullOrWhiteSpace(Terminal.TerminalKey)
            && !string.IsNullOrWhiteSpace(Terminal.Password);
    }

    public class TinkoffTerminal
    {
        public string TerminalKey { get; set; } = "";
        public string Password { get; set; } = "";
    }

    public class TinkoffReceiptSettings
    {
        public bool Enabled { get; set; } = false;

        /// <summary> Куда слать чек. У юзеров бота почты нет — указывается почта магазина </summary>
        public string Email { get; set; } = "";

        /// <summary> osn, usn_income, usn_income_outcome, esn, patent </summary>
        public string Taxation { get; set; } = "usn_income";

        /// <summary> none, vat0, vat10, vat20 … </summary>
        public string Tax { get; set; } = "none";
    }
}
