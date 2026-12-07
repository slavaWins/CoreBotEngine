using CoreBotEngine.Commons;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;
using CoreBotEngine.Messengers.Vk;
using CoreBotEngine.Payments.VkDonut;
using System.Text;

namespace CoreBotEngine.Rooms
{
    /// <summary>
    /// Проверка VK Доната (админ, только ВК): ссылка на разовый донат и регулярную поддержку + какие события прислал Long Poll.
    /// Открывается из "🛠 Админка".
    /// </summary>
    public class VkDonutTestRoom(VkDonutSettings settings, VkClient vk, VkDonutJournal journal) : BaseRoom
    {
        private const int ShowEvents = 5;
        private const int MaxRawLength = 400;

        public override async Task<BotResponse> HandleAsync()
        {
            if (!IsAdmin || Messenger != EMessenger.Vk || !settings.Enabled) return await GoHome();

            var sb = new StringBuilder("🧪 Проверка VK Доната\n");

            sb.Append("\n1️⃣ Разовый донат (от 50 ₽, деньги настоящие)\n");
            sb.Append(string.IsNullOrWhiteSpace(settings.OneTime.PostUrl)
                ? "⚠️ Укажите пост: Bot:Payments:VkDonut:OneTime:PostUrl"
                : $"{settings.OneTime.PostUrl}\nПод постом: «⋯» → «Отправить донат». Потом вернитесь и нажмите «🔄 Обновить».");
            sb.Append("\nСпособ оплаты в тарифах: ").Append(settings.IsOneTimeActive
                ? "включён"
                : "скрыт, пока не заданы PostUrl и EventTypes");

            sb.Append("\n\n2️⃣ Регулярная поддержка\n");
            sb.Append(settings.IsRegularActive ? await VkDonutRegularProvider.GetUrlAsync(settings, vk, Ct) : "выключена");

            sb.Append("\n\n📥 Последние события сообщества (с запуска бота):");

            var list = journal.Last(ShowEvents);
            if (list.Count == 0) sb.Append("\nпока ничего не пришло");

            foreach (var x in list)
            {
                sb.Append("\n\n").Append(FormatDateTime(x.At)).Append(" — ").Append(x.Event.Type);
                if (x.Event.UserId == UserVkId) sb.Append(" (это вы)");
                if (x.Event.Amount > 0) sb.Append(", ").Append(MoneyFormat.Format(x.Event.Amount, "RUB"));
                sb.Append("\n→ ").Append(x.Result);
                sb.Append('\n').Append(MessengerTextHelper.CutChars(x.Event.Raw, MaxRawLength));
            }

            SetText(sb.ToString());

            if (AddButton("🔄 Обновить", "refresh").Is) return await Refresh();
            AddLine();
            if (AddButton("💎 Тарифы", "tariffs").Is) return await SetRoom<TariffsRoom>();
            if (AddButton("⬅️ Назад", "back").Is) return await SetRoom<AdminRoom>();

            return Response;
        }

        private long UserVkId => long.TryParse(User.ExternalId, out var id) ? id : 0;
    }
}
