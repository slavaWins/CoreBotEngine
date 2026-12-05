using System.ComponentModel.DataAnnotations;
using Winscore.Contracts;

namespace CoreBotEngine.Data.Models
{
    public enum ESubscriptionStatus
    {
        /// <summary> Оплачена, автопродление включено (если провайдер умеет) </summary>
        Active = 1,

        /// <summary> Юзер отменил: доступ есть до PaidUntil, дальше не продлевается </summary>
        Canceled = 2,

        /// <summary> Срок вышел или заменена другим тарифом </summary>
        Expired = 3,
    }

    public enum EPaymentStatus
    {
        Pending = 1,
        Succeeded = 2,
        Canceled = 3,
        Failed = 4,
    }

    [Index(nameof(BotUserId))]
    [Index(nameof(Status))]
    public class SubscriptionModel : IBaseModel
    {
        public long Id { get; set; }

        public long BotUserId { get; set; }

        [MaxLength(64)]
        public string TariffKey { get; set; } = "";

        public ESubscriptionStatus Status { get; set; } = ESubscriptionStatus.Active;

        public DateTime PaidUntil { get; set; }

        [MaxLength(64)]
        public string ProviderKey { get; set; } = "";

        /// <summary> id подписки/рекуррента у платёжки, чтобы слать ей отмену </summary>
        [MaxLength(256)]
        public string? ProviderSubscriptionId { get; set; }

        public bool AutoRenew { get; set; }

        public DateTime? CanceledAt { get; set; }

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    [Index(nameof(BotUserId))]
    [Index(nameof(Status))]
    [Index(nameof(PaidAt))]
    public class PaymentModel : IBaseModel
    {
        public long Id { get; set; }

        public long BotUserId { get; set; }

        [MaxLength(64)]
        public string TariffKey { get; set; } = "";

        public decimal Amount { get; set; }

        [MaxLength(8)]
        public string Currency { get; set; } = "RUB";

        /// <summary> Сколько дней подписки даёт платёж </summary>
        public int Days { get; set; }

        [MaxLength(64)]
        public string ProviderKey { get; set; } = "";

        [MaxLength(256)]
        public string? ProviderPaymentId { get; set; }

        public EPaymentStatus Status { get; set; } = EPaymentStatus.Pending;

        public DateTime? PaidAt { get; set; }

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }
}
