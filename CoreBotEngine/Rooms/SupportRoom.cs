using CoreBotEngine.Engine;
using CoreBotEngine.Support;

namespace CoreBotEngine.Rooms
{
    /// <summary>
    /// Техподдержка: всё, что юзер напишет текстом, уходит админам.
    /// Открыть из своего рума: return await SetRoom&lt;SupportRoom&gt;();
    /// </summary>
    public class SupportRoom(SupportService support) : BaseRoom
    {
        public override async Task<BotResponse> HandleAsync()
        {
            if (!string.IsNullOrWhiteSpace(Text))
            {
                var delivered = await support.SendToAdminsAsync(User, Text.Trim(), Ct);

                return delivered > 0
                    ? await GoHome("✅ Сообщение отправлено в поддержку. Ответ придёт сюда, в этот чат.")
                    : await Refresh("😔 Не получилось отправить, попробуйте позже.");
            }

            SetText("✉️ Техподдержка\n\n"
                + "Опишите вопрос или проблему одним сообщением — мы ответим сюда же.");

            if (AddButton("⬅️ Назад", "back").Is) return await GoHome();

            return Response;
        }
    }
}
