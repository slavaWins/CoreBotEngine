using CoreBotEngine.Commons;

namespace CoreBotEngine.Tests
{
    public class BotAssetsTests
    {
        [Theory]
        [InlineData("https://site.ru/a.jpg", true)]
        [InlineData("HTTP://site.ru/a.jpg", true)]
        [InlineData("Images/a.jpg", false)]
        public void IsUrl(string path, bool expected) => Assert.Equal(expected, BotAssets.IsUrl(path));

        [Theory]
        [InlineData("Images/a.jpg")]
        [InlineData("Images\\a.jpg")]
        public void Resolve_Relative_GoesToAssets(string path) =>
            Assert.Equal(Path.Combine(BotAssets.Root, "Images", "a.jpg"), BotAssets.Resolve(path));

        [Fact]
        public void Resolve_UrlAndAbsolute_StayAsIs()
        {
            var absolute = Path.GetFullPath("a.jpg");
            Assert.Equal(absolute, BotAssets.Resolve(absolute));
            Assert.Equal("https://site.ru/a.jpg", BotAssets.Resolve("https://site.ru/a.jpg"));
        }
    }
}
