using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Engine
{
    /// <summary> Апдейт из транспорта -> свой DI scope -> BotEngine </summary>
    public class BotUpdateDispatcher(IServiceScopeFactory scopeFactory)
    {
        public async Task DispatchAsync(BotIncomingMessage msg, CancellationToken ct)
        {
            if (string.IsNullOrEmpty(msg.UserId) || string.IsNullOrEmpty(msg.ChatId)) return;

            using var scope = scopeFactory.CreateScope();

            try
            {
                if (msg.IsGroupChat)
                {
                    await scope.ServiceProvider.GetRequiredService<GroupChatHandler>().HandleAsync(msg, ct);
                    return;
                }

                var engine = scope.ServiceProvider.GetRequiredService<BotEngine>();
                await engine.ProcessAsync(msg, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "[BotEngine] update failed {Messenger} user {UserId}", msg.Messenger, msg.UserId);
            }
        }
    }

    /// <summary> Отправка ответа юзеру + лог </summary>
    public class BotSender(MessengerHub hub, BotMessageLogRepository logs)
    {
        public Task<bool> SendAsync(BotUserModel user, BotResponse response, CancellationToken ct = default)
            => SendAsync(user, response.ToOutgoing(), ct);

        public async Task<bool> SendAsync(BotUserModel user, BotOutgoingMessage message, CancellationToken ct = default)
        {
            var client = hub.Get(user.Messenger);
            if (!client.IsEnabled)
            {
                Log.Warning("[Sender] {Messenger} disabled, message to #{UserId} dropped", user.Messenger, user.Id);
                return false;
            }

            try
            {
                await client.SendAsync(user.ChatId, message, ct);
                await logs.LogAsync(user, EMessageDirection.Out, message.Text, null);
                return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("[Sender] send to #{UserId} ({Messenger}) failed: {Err}", user.Id, user.Messenger, ex.Message);
                return false;
            }
        }
    }

    /// <summary> Проактивные сообщения вне диалога (оплата пришла, подписка кончилась, рассылки) </summary>
    public class BotNotifier(IServiceScopeFactory scopeFactory)
    {
        public async Task<bool> SendTextAsync(long botUserId, string text, CancellationToken ct = default)
        {
            using var scope = scopeFactory.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<BotUserRepository>();
            var sender = scope.ServiceProvider.GetRequiredService<BotSender>();

            var user = await users.GetAsync(botUserId);
            if (user == null || user.IsBlocked) return false;

            // Keyboard = null -> клавиатуру у юзера не трогаем
            return await sender.SendAsync(user, new BotOutgoingMessage { Text = text }, ct);
        }

        /// <summary>
        /// Перевести юзера в рум и отправить его экран с клавиатурой (notice — сверху текста).
        /// roomName = null — главная. onlyIf — только если юзер сейчас в нужном состоянии. Вернёт false, если не отправлено.
        /// </summary>
        public async Task<bool> PushRoomAsync(long botUserId, string? roomName, int step, string? notice,
            Func<BotUserModel, bool>? onlyIf = null, CancellationToken ct = default)
        {
            using var scope = scopeFactory.CreateScope();
            var engine = scope.ServiceProvider.GetRequiredService<BotEngine>();
            return await engine.PushRoomAsync(botUserId, roomName, step, notice, onlyIf, ct);
        }
    }
}
