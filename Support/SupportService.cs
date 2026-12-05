using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Support
{
    /// <summary>
    /// Пересылка обращений в поддержку всем админам (Bot:Admins) в ТГ и ВК.
    /// Админ получит сообщение, только если хоть раз писал боту в этом мессенджере.
    /// Ответ: /reply {id} текст — прямо в бота.
    /// </summary>
    public class SupportService(BotEngineSettings settings, BotUserRepository users, BotSender sender)
    {
        public const int MaxLength = 2000;

        /// <returns> Скольким админам доставлено </returns>
        public async Task<int> SendToAdminsAsync(BotUserModel from, string text, CancellationToken ct = default)
        {
            if (text.Length > MaxLength) text = text[..MaxLength] + "…";

            var tgAdmins = settings.Admins.Telegram.Select(x => x.Trim()).ToList();
            var vkAdmins = settings.Admins.Vk.Select(x => x.Trim()).ToList();

            var admins = await users.GetDbSet().AsNoTracking()
                .Where(x => (x.Messenger == EMessenger.Telegram && tgAdmins.Contains(x.ExternalId))
                         || (x.Messenger == EMessenger.Vk && vkAdmins.Contains(x.ExternalId)))
                .ToListAsync(ct);

            if (admins.Count == 0)
            {
                Log.Warning("[Support] no admins found in bot_users — admin must write to the bot first");
                return 0;
            }

            var messenger = from.Messenger == EMessenger.Telegram ? "ТГ" : "ВК";
            var userName = string.IsNullOrEmpty(from.UserName) ? "" : " @" + from.UserName;

            var message = "📩 Поддержка\n"
                + $"От: {from.DisplayName}{userName} | {messenger} | #{from.Id}\n\n"
                + text
                + $"\n\nОтветить: /reply {from.Id} текст";

            int delivered = 0;
            foreach (var admin in admins)
            {
                if (await sender.SendAsync(admin, new BotOutgoingMessage { Text = message }, ct)) delivered++;
            }

            Log.Information("[Support] message from #{UserId} delivered to {Count} admins", from.Id, delivered);
            return delivered;
        }
    }
}
