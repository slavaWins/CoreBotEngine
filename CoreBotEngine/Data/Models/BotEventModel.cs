using System.ComponentModel.DataAnnotations;
using Winscore.Contracts;

namespace CoreBotEngine.Data.Models
{
    /// <summary>
    /// Событие воронки. Пишется один раз на юзера (уникальный индекс), время — когда впервые случилось.
    /// Бот может трекать свои события: await TrackAsync("game_first_roll") в руме.
    /// </summary>
    [Index(nameof(BotUserId), nameof(Key), IsUnique = true)]
    [Index(nameof(Key))]
    public class BotEventModel : IBaseModel
    {
        public long Id { get; set; }

        public long BotUserId { get; set; }

        [MaxLength(64)]
        public string Key { get; set; } = "";

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    /// <summary> События движка </summary>
    public static class BotEvents
    {
        /// <summary> Увидел экран "доступно по подписке" </summary>
        public const string PaywallShown = "paywall_shown";

        /// <summary> Открыл список тарифов (дошёл до кнопок оплаты) </summary>
        public const string TariffsOpened = "tariffs_opened";
    }
}
