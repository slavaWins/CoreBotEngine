namespace CoreBotEngine.Payments.VkDonut
{
    /// <summary>
    /// Секция Bot:Payments:VkDonut — VK Донат сообщества, в котором живёт бот. Только для юзеров ВК.
    /// Ключей нет: ВК присылает события в тот же Long Poll, что и сообщения
    /// (Управление -> Работа с API -> Long Poll API -> Типы событий -> VK Донат).
    /// </summary>
    public class VkDonutSettings
    {
        public bool Enabled { get; set; } = false;

        public VkDonutRegularSettings Regular { get; set; } = new();

        public VkDonutOneTimeSettings OneTime { get; set; } = new();

        public bool IsRegularActive => Enabled && Regular.Enabled;

        /// <summary>
        /// Разовый донат как способ оплаты показываем, только когда известно, каким событием ВК о нём сообщает.
        /// Иначе юзер заплатит, а бот об этом не узнает.
        /// </summary>
        public bool IsOneTimeActive => Enabled && OneTime.Enabled
            && !string.IsNullOrWhiteSpace(OneTime.PostUrl)
            && OneTime.EventTypes.Any(x => !string.IsNullOrWhiteSpace(x));

        public bool IsOneTimeEvent(string type) =>
            OneTime.EventTypes.Any(x => string.Equals(x?.Trim(), type, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary> "Регулярная поддержка": ВК сам списывает раз в 30 дней </summary>
    public class VkDonutRegularSettings
    {
        public bool Enabled { get; set; } = true;

        public string Title { get; set; } = "💛 VK Донат (ежемесячно)";

        /// <summary> Страница оформления. Пусто — https://vk.com/donut/club{id сообщества} </summary>
        public string Url { get; set; } = "";
    }

    /// <summary> "Разовые донаты": юзер отправляет донат под постом сообщества, сумму выбирает сам </summary>
    public class VkDonutOneTimeSettings
    {
        public bool Enabled { get; set; } = true;

        public string Title { get; set; } = "💛 VK Донат (разово)";

        /// <summary> Пост, под которым юзер отправит донат: https://vk.com/wall-123_45 </summary>
        public string PostUrl { get; set; } = "";

        /// <summary>
        /// Типы событий Long Poll, которые считать разовым донатом. В документации ВК такого события нет —
        /// настоящий тип (если ВК его шлёт) покажет VkDonutTestRoom. В событии нужны user_id (или from_id) и amount в рублях.
        /// </summary>
        public List<string> EventTypes { get; set; } = new();
    }
}
