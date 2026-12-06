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

    /// <summary> Отправка ответа юзеру + лог. Notify-сообщения: правка последнего или новое </summary>
    public class BotSender(MessengerHub hub, BotMessageLogRepository logs, NotifyMessageStore notifyStore)
    {
        /// <summary> Ответ рума. Если рум пометил ответ Response.AsNotify(slot) — запомним его как notify-сообщение </summary>
        public async Task<bool> SendAsync(BotUserModel user, BotResponse response, CancellationToken ct = default)
        {
            var (ok, messageId) = await SendCoreAsync(user, response.ToOutgoing(), ct);

            if (ok && response.NotifySlot != null)
            {
                if (messageId != null) notifyStore.Remember(user.Id, response.NotifySlot, messageId);
                else notifyStore.Forget(user.Id, response.NotifySlot);
            }

            return ok;
        }

        public async Task<bool> SendAsync(BotUserModel user, BotOutgoingMessage message, CancellationToken ct = default)
            => (await SendCoreAsync(user, message, ct)).Ok;

        /// <summary>
        /// Notify-сообщение: отредактировать последнее notify-сообщение юзера в этом слоте,
        /// а если его нет, оно давнее (Bot:Notify) или не редактируется — отправить новое.
        /// Клавиатуру не трогает. Так прогресс/статус не затирает экраны настроек, оплаты и т.д.
        /// </summary>
        public async Task<bool> NotifyAsync(BotUserModel user, string text, string slot = NotifySlots.Main, CancellationToken ct = default)
        {
            var client = hub.Get(user.Messenger);
            if (!client.IsEnabled) return false;

            var last = notifyStore.GetEditable(user.Id, slot);
            if (last != null)
            {
                try
                {
                    if (await client.EditTextAsync(user.ChatId, last.MessageId, text, ct)) return true;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning("[Sender] edit notify of #{UserId} ({Messenger}) failed: {Err}", user.Id, user.Messenger, ex.Message);
                }
            }

            var (ok, messageId) = await SendCoreAsync(user, new BotOutgoingMessage { Text = text }, ct);

            if (ok && messageId != null) notifyStore.Remember(user.Id, slot, messageId);
            else notifyStore.Forget(user.Id, slot);

            return ok;
        }

        /// <summary> Сколько живёт сообщение для тихой правки (ВК правит до 24 ч) </summary>
        public static readonly TimeSpan SilentEditMaxAge = TimeSpan.FromHours(23);

        /// <summary>
        /// Только правка последнего notify-сообщения в слоте — новое НЕ отправляется. Для таймеров, которые
        /// обновляются сами: если сообщение уехало вверх (Bot:Notify:EditMaxMessagesAfter), старше 23 ч или не
        /// редактируется — вернёт false и ничего не пришлёт (не спамим). Возраст EditMaxAgeMinutes не учитывается.
        /// </summary>
        public async Task<bool> TryEditNotifyAsync(BotUserModel user, string text, string slot = NotifySlots.Main, CancellationToken ct = default)
        {
            var client = hub.Get(user.Messenger);
            if (!client.IsEnabled) return false;

            var last = notifyStore.GetForSilentEdit(user.Id, slot, SilentEditMaxAge);
            if (last == null) return false;

            try
            {
                if (await client.EditTextAsync(user.ChatId, last.MessageId, text, ct)) return true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("[Sender] silent edit of #{UserId} ({Messenger}) failed: {Err}", user.Id, user.Messenger, ex.Message);
            }

            // не редактируется — больше не пытаемся, пока рум не пришлёт новое
            notifyStore.Forget(user.Id, slot);
            return false;
        }

        private async Task<(bool Ok, string? MessageId)> SendCoreAsync(BotUserModel user, BotOutgoingMessage message, CancellationToken ct)
        {
            var client = hub.Get(user.Messenger);
            if (!client.IsEnabled)
            {
                Log.Warning("[Sender] {Messenger} disabled, message to #{UserId} dropped", user.Messenger, user.Id);
                return (false, null);
            }

            try
            {
                var messageId = await client.SendAsync(user.ChatId, message, ct);
                notifyStore.OnChatMessage(user.Id);
                await logs.LogAsync(user, EMessageDirection.Out, message.Text, null);
                return (true, messageId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Warning("[Sender] send to #{UserId} ({Messenger}) failed: {Err}", user.Id, user.Messenger, ex.Message);
                return (false, null);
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

            var user = await users.GetCachedAsync(botUserId, ct);
            if (user == null || user.IsBlocked) return false;

            // Keyboard = null -> клавиатуру у юзера не трогаем
            return await sender.SendAsync(user, new BotOutgoingMessage { Text = text }, ct);
        }

        /// <summary>
        /// Notify-сообщение вне диалога: правит последнее notify-сообщение юзера в слоте или шлёт новое
        /// (см. BotSender.NotifyAsync). Клавиатуру не трогает.
        /// </summary>
        public async Task<bool> NotifyAsync(long botUserId, string text, string slot = NotifySlots.Main, CancellationToken ct = default)
        {
            using var scope = scopeFactory.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<BotUserRepository>();
            var sender = scope.ServiceProvider.GetRequiredService<BotSender>();

            var user = await users.GetCachedAsync(botUserId, ct);
            if (user == null || user.IsBlocked) return false;

            return await sender.NotifyAsync(user, text, slot, ct);
        }

        /// <summary>
        /// Тихая правка notify-сообщения вне диалога: только редактирование, новое не шлётся
        /// (см. BotSender.TryEditNotifyAsync). Для таймеров, которые обновляются сами.
        /// </summary>
        public async Task<bool> TryEditNotifyAsync(long botUserId, string text, string slot = NotifySlots.Main, CancellationToken ct = default)
        {
            using var scope = scopeFactory.CreateScope();
            var users = scope.ServiceProvider.GetRequiredService<BotUserRepository>();
            var sender = scope.ServiceProvider.GetRequiredService<BotSender>();

            var user = await users.GetCachedAsync(botUserId, ct);
            if (user == null || user.IsBlocked) return false;

            return await sender.TryEditNotifyAsync(user, text, slot, ct);
        }

        /// <summary>
        /// Перевести юзера в рум и отправить его экран с клавиатурой (notice — сверху текста).
        /// roomName = null — главная. onlyIf — только если юзер сейчас в нужном состоянии. Вернёт false, если не отправлено.
        /// dataJson — контекст для рума (GetData&lt;T&gt;() там), RoomData.Serialize(obj).
        /// </summary>
        public async Task<bool> PushRoomAsync(long botUserId, string? roomName, int step, string? notice,
            Func<BotUserModel, bool>? onlyIf = null, CancellationToken ct = default, string? dataJson = null)
        {
            using var scope = scopeFactory.CreateScope();
            var engine = scope.ServiceProvider.GetRequiredService<BotEngine>();
            return await engine.PushRoomAsync(botUserId, roomName, step, notice, onlyIf, ct, dataJson);
        }
    }
}
