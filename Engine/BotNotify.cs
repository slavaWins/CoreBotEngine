using System.Collections.Concurrent;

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
    /// Живёт в памяти: после рестарта бота просто отправится новое сообщение вместо правки.
    /// </summary>
    public class NotifyMessageStore(NotifySettings settings)
    {
        public sealed record Entry(string MessageId, DateTime SentAt, long CounterAtSend);

        private readonly ConcurrentDictionary<long, long> _counters = new();
        private readonly ConcurrentDictionary<(long UserId, string Slot), Entry> _last = new();

        /// <summary> В чате юзера появилось сообщение (любое: от юзера или от бота) </summary>
        public void OnChatMessage(long botUserId) => _counters.AddOrUpdate(botUserId, 1, (_, v) => v + 1);

        public void Remember(long botUserId, string slot, string messageId)
            => _last[(botUserId, slot)] = new Entry(messageId, DateTime.UtcNow, Counter(botUserId));

        public void Forget(long botUserId, string slot) => _last.TryRemove((botUserId, slot), out _);

        /// <summary> Последнее notify-сообщение в слоте, если его ещё имеет смысл править. Иначе null </summary>
        public Entry? GetEditable(long botUserId, string slot)
        {
            if (!_last.TryGetValue((botUserId, slot), out var e)) return null;

            var tooOld = DateTime.UtcNow - e.SentAt > TimeSpan.FromMinutes(settings.EditMaxAgeMinutes);
            var buried = Counter(botUserId) - e.CounterAtSend > settings.EditMaxMessagesAfter;

            return tooOld || buried ? null : e;
        }

        /// <summary>
        /// Последнее notify-сообщение в слоте для "тихой" правки (таймер, который обновляется сам):
        /// возраст EditMaxAgeMinutes не учитывается, только maxAge (ТГ правит до 48 ч, ВК — до 24 ч)
        /// и сколько сообщений было после него. Уехало вверх или слишком старое — null.
        /// </summary>
        public Entry? GetForSilentEdit(long botUserId, string slot, TimeSpan maxAge)
        {
            if (!_last.TryGetValue((botUserId, slot), out var e)) return null;

            var tooOld = DateTime.UtcNow - e.SentAt > maxAge;
            var buried = Counter(botUserId) - e.CounterAtSend > settings.EditMaxMessagesAfter;

            return tooOld || buried ? null : e;
        }

        private long Counter(long botUserId) => _counters.TryGetValue(botUserId, out var v) ? v : 0;
    }
}
