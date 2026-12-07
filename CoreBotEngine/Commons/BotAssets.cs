namespace CoreBotEngine.Commons
{
    /// <summary>
    /// Ассеты бота: папка Assets в проекте бота, копируется рядом с dll при сборке.
    ///   AddImage("Images/demo1.jpg")  -> {папка приложения}/Assets/Images/demo1.jpg
    /// Абсолютный путь и http(s) ссылка остаются как есть.
    /// </summary>
    public static class BotAssets
    {
        public static string Root { get; set; } = Path.Combine(AppContext.BaseDirectory, "Assets");

        public static bool IsUrl(string path) =>
            path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

        public static string Resolve(string path)
        {
            if (IsUrl(path) || Path.IsPathRooted(path)) return path;

            var relative = path.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(Root, relative);
        }
    }
}
