using System.ComponentModel.DataAnnotations;
using Winscore.Contracts;

namespace CoreBotEngine.Data.Models
{
    /// <summary>
    /// Последнее notify-сообщение юзера в слоте (NotifyMessageStore). Хранится, чтобы после рестарта бота
    /// таймеры/прогресс продолжали править то же сообщение, а не слали новое или замолкали.
    /// </summary>
    [Index(nameof(BotUserId), nameof(Slot), IsUnique = true)]
    public class BotNotifyMessageModel : IBaseModel
    {
        public long Id { get; set; }

        public long BotUserId { get; set; }

        [MaxLength(64)]
        public string Slot { get; set; } = "";

        /// <summary> id сообщения в мессенджере </summary>
        [MaxLength(64)]
        public string MessageId { get; set; } = "";

        public DateTime SentAt { get; set; }

        /// <summary> ТГ: inline-кнопки сообщения (BotKeyboard в JSON), чтобы не потерять их при правке </summary>
        public string? InlineKeyboardJson { get; set; }

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }
}
