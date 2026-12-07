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

        public bool IsRegularActive => Enabled && Regular.Enabled;
    }

    /// <summary> "Регулярная поддержка": ВК сам списывает раз в 30 дней </summary>
    public class VkDonutRegularSettings
    {
        public bool Enabled { get; set; } = true;

        public string Title { get; set; } = "💛 VK Донат (ежемесячно)";
    }
}
