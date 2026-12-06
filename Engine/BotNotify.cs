using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Messengers;
using System.Collections.Concurrent;
using System.Text.Json;

namespace CoreBotEngine.Engine
{
    /// <summary> Секция Bot:Notify — когда notify-сообщение считается "давним" и вместо правки шлётся новое </summary>
    public class NotifySettings
    {
        /// <summary> Старше скольки минут notify-сообщение уже не правим, а шлём новое </summary>
        public int EditMaxAgeMinutes { get; set; } = 30;

        /// <summary>
        /// Сколько сообщений в чате (и юзера, и бота) может быть после notify, чтобы его ещё правили.
        /// Больше — сообщение уехало вверх, юзер правку не увидит — шлём новое.
        /// </summary>
        public int EditMaxMessagesAfter { get; set; } = 6;
    }

    /// <summary> Имена слотов notify. У юзера в каждом слоте помнится одно последнее сообщение </summary>
    public static class NotifySlots
    {
        /// <summary> Общий слот по умолчанию </summary>
        public const string Main = "main";

        /// <summary> Слот таймерного действия (у каждого действия своё сообщение) </summary>
        public static string TimedAction(long actionId) => "timed:" + actionId;
    }

    /// <summary>
    /// Помнит последнее notify-сообщение юзера (по слотам) и сколько сообщений было в чате после него.
    /// В памяти + в БД (bot_notify_messages): после рестарта бота запись поднимается из БД, а сколько сообщений было
    /// после неё — считается по логу bot_messages. Так таймеры продолжают править то же сообщение.
    /// </summary>
    public class NotifyMessageStore(NotifySettings settings, IServiceScopeFactory scopeFactory)
    {
        /// <summary> InlineKeyboard — inline-кнопки сообщения (ТГ), чтобы не потерять их при правке </summary>
        public sealed record Entry(string MessageId, DateTime SentAt, long CounterAtSend, BotKeyboard? InlineKeyboard = null);

        /// <summary> Старше — не поднимаем из БД и чистим: ТГ правит до 48 ч </summary>
        private static readonly TimeSpan KeepInDb = TimeSpan.FromHours(48);

        private readonly ConcurrentDictionary<long, long> _counters = new();
        private readonly ConcurrentDictionary<(long UserId, string Slot), Entry> _last = new();

        /// <summary> Слоты, которые уже искали в БД после старта (чтобы не ходить в БД на каждый тик) </summary>
        private readonly ConcurrentDictionary<(long UserId, string Slot), byte> _checked = new();

        /// <summary> В чате юзера появилось сообщение (любое: от юзера или от бота) </summary>
        public void OnChatMessage(long botUserId) => _counters.AddOrUpdate(botUserId, 1, (_, v) => v + 1);

        public async Task RememberAsync(long botUserId, string slot, string messageId, BotKeyboard? inlineKeyboard = null)
        {
            var now = DateTime.UtcNow;
            _last[(botUserId, slot)] = new Entry(messageId, now, Counter(botUserId), inlineKeyboard);
            _checked[(botUserId, slot)] = 1;

            try
            {
                using var scope = scopeFactory.CreateScope();
                var repo = scope.ServiceProvider.GetRequiredService<BotNotifyMessageRepository>();

                var json = inlineKeyboard is { IsEmpty: false } ? JsonSerializer.Serialize(inlineKeyboard) : null;
                await repo.UpsertAsync(botUserId, slot, messageId, now, json);
                await repo.DeleteOlderAsync(botUserId, now - KeepInDb);
            }
            catch (Exception ex)
            {
                Log.Warning("[Notify] save #{UserId} {Slot} failed: {Err}", botUserId, slot, ex.Message);
            }
        }

        public async Task ForgetAsync(long botUserId, string slot)
        {
            _last.TryRemove((botUserId, slot), out _);
            _checked[(botUserId, slot)] = 1;

            try
            {
                using var scope = scopeFactory.CreateScope();
                await scope.ServiceProvider.GetRequiredService<BotNotifyMessageRepository>().DeleteAsync(botUserId, slot);
            }
            catch (Exception ex)
            {
                Log.Warning("[Notify] forget #{UserId} {Slot} failed: {Err}", botUserId, slot, ex.Message);
            }
        }

        /// <summary> У сообщения сменились inline-кнопки (правка с новой клавиатурой). Время и счётчик не трогаем </summary>
        public async Task SetKeyboardAsync(long botUserId, string slot, BotKeyboard? inlineKeyboard)
        {
            if (_last.TryGetValue((botUserId, slot), out var e)) _last[(botUserId, slot)] = e with { InlineKeyboard = inlineKeyboard };

            try
            {
                using var scope = scopeFactory.CreateScope();
                var json = inlineKeyboard is { IsEmpty: false } ? JsonSerializer.Serialize(inlineKeyboard) : null;
                await scope.ServiceProvider.GetRequiredService<BotNotifyMessageRepository>().SetKeyboardAsync(botUserId, slot, json);
            }
            catch (Exception ex)
            {
                Log.Warning("[Notify] keyboard #{UserId} {Slot} failed: {Err}", botUserId, slot, ex.Message);
            }
        }

        /// <summary> Последнее notify-сообщение в слоте, если его ещё имеет смысл править. Иначе null </summary>
        public async Task<Entry?> GetEditableAsync(long botUserId, string slot)
        {
            var e = await GetAsync(botUserId, slot);
            if (e == null) return null;

            var tooOld = DateTime.UtcNow - e.SentAt > TimeSpan.FromMinutes(settings.EditMaxAgeMinutes);
            var buried = Counter(botUserId) - e.CounterAtSend > settings.EditMaxMessagesAfter;

            return tooOld || buried ? null : e;
        }

        /// <summary>
        /// Последнее notify-сообщение в слоте для "тихой" правки (таймер, который обновляется сам):
        /// возраст EditMaxAgeMinutes не учитывается, только maxAge (ТГ правит до 48 ч, ВК — до 24 ч)
        /// и сколько сообщений было после него. Уехало вверх или слишком старое — null.
        /// </summary>
        public async Task<Entry?> GetForSilentEditAsync(long botUserId, string slot, TimeSpan maxAge)
        {
            var e = await GetAsync(botUserId, slot);
            if (e == null) return null;

            var tooOld = DateTime.UtcNow - e.SentAt > maxAge;
            var buried = Counter(botUserId) - e.CounterAtSend > settings.EditMaxMessagesAfter;

            return tooOld || buried ? null : e;
        }

        /// <summary> Из памяти, а после рестарта — один раз из БД </summary>
        private async Task<Entry?> GetAsync(long botUserId, string slot)
        {
            var key = (botUserId, slot);
            if (_last.TryGetValue(key, out var e)) return e;
            if (!_checked.TryAdd(key, 1)) return null;

            try
            {
                using var scope = scopeFactory.CreateScope();
                var row = await scope.ServiceProvider.GetRequiredService<BotNotifyMessageRepository>().FindAsync(botUserId, slot);
                if (row == null || DateTime.UtcNow - row.SentAt > KeepInDb) return null;

                // сколько сообщений было в чате после него — по логу (счётчик в памяти после рестарта пустой)
                var after = await scope.ServiceProvider.GetRequiredService<BotMessageLogRepository>().CountAfterAsync(botUserId, row.SentAt);

                BotKeyboard? kb = null;
                if (!string.IsNullOrEmpty(row.InlineKeyboardJson))
                {
                    try { kb = JsonSerializer.Deserialize<BotKeyboard>(row.InlineKeyboardJson); }
                    catch { kb = null; }
                }

                e = new Entry(row.MessageId, row.SentAt, Counter(botUserId) - after, kb);

                // пока ходили в БД, могли прислать новое — его не затираем
                return _last.GetOrAdd(key, e);
            }
            catch (Exception ex)
            {
                Log.Warning("[Notify] load #{UserId} {Slot} failed: {Err}", botUserId, slot, ex.Message);
                _checked.TryRemove(key, out _);
                return null;
            }
        }

        private long Counter(long botUserId) => _counters.TryGetValue(botUserId, out var v) ? v : 0;
    }
}
