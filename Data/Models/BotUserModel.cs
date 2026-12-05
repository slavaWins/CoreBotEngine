using CoreBotEngine.Messengers;
using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Winscore.Contracts;

namespace CoreBotEngine.Data.Models
{
    /// <summary> Пользователь бота. Один человек в ТГ и в ВК — это два разных юзера </summary>
    [Index(nameof(Messenger), nameof(ExternalId), IsUnique = true)]
    [Index(nameof(CreatedAt))]
    public class BotUserModel : IBaseModel
    {
        public long Id { get; set; }

        public EMessenger Messenger { get; set; }

        /// <summary> id юзера в мессенджере </summary>
        [MaxLength(64)]
        public string ExternalId { get; set; } = "";

        /// <summary> Куда отвечать (chat.id / peer_id) </summary>
        [MaxLength(64)]
        public string ChatId { get; set; } = "";

        [MaxLength(128)]
        public string? FirstName { get; set; }

        [MaxLength(128)]
        public string? LastName { get; set; }

        [MaxLength(128)]
        public string? UserName { get; set; }

        /// <summary> Текущий рум (имя класса) </summary>
        [MaxLength(128)]
        public string Room { get; set; } = "";

        public int RoomStep { get; set; }

        /// <summary> Контекст рума (json) — то что передали через SetRoom(..., data) </summary>
        public string? RoomDataJson { get; set; }

        /// <summary> Последняя отправленная клавиатура: текст кнопки -> action. Нужна для ТГ, где приходит только текст </summary>
        public string? LastKeyboardJson { get; set; }

        public bool IsBlocked { get; set; }

        public DateTime? LastActivityAt { get; set; }

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }

        [NotMapped]
        public string DisplayName => !string.IsNullOrWhiteSpace(FirstName) ? FirstName!
            : !string.IsNullOrWhiteSpace(UserName) ? UserName!
            : "#" + Id;
    }
}
