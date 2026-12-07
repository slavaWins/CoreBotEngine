using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;
using CoreBotEngine.Payments;

namespace CoreBotEngine.Engine
{
    /// <summary> Всё про текущее сообщение: юзер, запрос, ответ, подписка (аналог UserData + request) </summary>
    public class BotSession
    {
        public required BotUserModel User { get; init; }

        public required BotRequest Request { get; init; }

        public required IMessengerClient Client { get; init; }

        public required TariffCatalog Tariffs { get; init; }

        public BotResponse Response { get; set; } = new();

        public bool IsAdmin { get; init; }

        /// <summary> Юзер зарегался этим сообщением </summary>
        public bool IsNewUser { get; init; }

        /// <summary> Активная подписка (оплачена и не истекла). null — бесплатный тариф </summary>
        public SubscriptionModel? Subscription { get; set; }

        /// <summary> Уровень подписки (по тарифу активной подписки). None — бесплатный </summary>
        public ESubscriptionPlan Plan => Tariffs.PlanOf(Subscription?.TariffKey);

        /// <summary> Уведомления, которые добавятся сверху ответа (SetRoom/SetStep/GoHome с notice) </summary>
        public List<string> Notices { get; } = new();

        public CancellationToken CancellationToken { get; init; }

        internal BotEngine Engine { get; init; } = null!;
    }
}
