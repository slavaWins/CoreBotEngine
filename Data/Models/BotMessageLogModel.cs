using CoreBotEngine.Messengers;
using System.ComponentModel.DataAnnotations;
using Winscore.Contracts;

namespace CoreBotEngine.Data.Models
{
    public enum EMessageDirection
    {
        In = 1,
        Out = 2,
    }

    [Index(nameof(BotUserId))]
    [Index(nameof(CreatedAt))]
    public class BotMessageLogModel : IBaseModel
    {
        public long Id { get; set; }

        public long BotUserId { get; set; }

        public EMessenger Messenger { get; set; }

        public EMessageDirection Direction { get; set; }

        [MaxLength(2000)]
        public string Text { get; set; } = "";

        [MaxLength(256)]
        public string? Action { get; set; }

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }
}
