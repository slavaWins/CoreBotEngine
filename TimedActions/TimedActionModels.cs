using CoreBotEngine.Data;
using CoreBotEngine.Engine;
using System.ComponentModel.DataAnnotations;
using Winscore.Contracts;
using Winscore.Repositories;

namespace CoreBotEngine.TimedActions
{
    public enum ETimedActionStatus
    {
        /// <summary> Идёт (таймер тикает) </summary>
        Active = 1,

        /// <summary> Время вышло, результат ещё не забрали (юзер был в другом руме) </summary>
        Ready = 2,

        /// <summary> Результат забран — юзер переведён в ResultRoom </summary>
        Claimed = 3,

        Cancelled = 4,
    }

    /// <summary>
    /// Действие "по таймеру": открыть ящик, отремонтировать машину и т.п.
    /// Идёт Duration, прогресс правится в notify-сообщении, в конце юзер уходит в ResultRoom с контекстом DataJson.
    /// </summary>
    [Index(nameof(Status), nameof(NextTickAt))]
    [Index(nameof(BotUserId), nameof(Status))]
    public class TimedActionModel : IBaseModel
    {
        public long Id { get; set; }

        public long BotUserId { get; set; }

        /// <summary> Тип действия ("chest.open", "car.repair:15"). У юзера одновременно одно открытое действие с таким ключом </summary>
        [MaxLength(128)]
        public string Key { get; set; } = "";

        /// <summary> Заголовок в сообщении прогресса: "📦 Открываем ящик" </summary>
        [MaxLength(256)]
        public string Title { get; set; } = "";

        /// <summary> Доп. строка под заголовком (необязательно) </summary>
        [MaxLength(1024)]
        public string? Description { get; set; }

        /// <summary> Текст в конце вместо "✅ Готово!" </summary>
        [MaxLength(1024)]
        public string? DoneText { get; set; }

        public ETimedActionStatus Status { get; set; } = ETimedActionStatus.Active;

        public DateTime StartedAt { get; set; }

        public DateTime EndsAt { get; set; }

        /// <summary> Когда воркеру снова посмотреть на действие: следующее авто-обновление или конец. null — не нужно </summary>
        public DateTime? NextTickAt { get; set; }

        /// <summary> Сколько было авто-обновлений сообщения (лимит Bot:TimedActions:MaxAutoUpdates) </summary>
        public int UpdatesCount { get; set; }

        /// <summary> Когда юзер последний раз видел прогресс (авто-обновление, кнопка "Обновить", вход в рум) </summary>
        public DateTime? LastUpdateAt { get; set; }

        /// <summary> Куда перевести юзера в конце </summary>
        [MaxLength(128)]
        public string ResultRoom { get; set; } = "";

        public int ResultStep { get; set; }

        /// <summary> Контекст для ResultRoom (GetData&lt;T&gt;() там) </summary>
        public string? DataJson { get; set; }

        /// <summary> Перевести в ResultRoom, даже если юзер ушёл из рума ожидания </summary>
        public bool ForceTransition { get; set; }

        public DateTime? FinishedAt { get; set; }

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    /// <summary> Секция Bot:TimedActions </summary>
    public class TimedActionsSettings
    {
        /// <summary> Сообщение прогресса правится не чаще, чем раз в N секунд </summary>
        public int MinUpdateIntervalSeconds { get; set; } = 3;

        /// <summary> И не больше N авто-обновлений за всё действие (финальное "Готово" не считается) </summary>
        public int MaxAutoUpdates { get; set; } = 6;

        /// <summary> Как часто воркер проверяет таймеры, мс </summary>
        public int TickMilliseconds { get; set; } = 1000;

        /// <summary> Длина прогресс-бара </summary>
        public int BarLength { get; set; } = 10;

        /// <summary> Подсказка, если действие закончилось, а юзер в другом руме </summary>
        public string ClaimHint { get; set; } = "👉 Забрать результат: /timers";
    }

    /// <summary>
    /// Что запустить. Пример:
    ///   new TimedActionRequest { Key = "chest.open", Title = "📦 Открываем ящик", Duration = TimeSpan.FromSeconds(7), Data = reward }
    ///       .ResultIn&lt;ChestRewardRoom&gt;()
    /// </summary>
    public class TimedActionRequest
    {
        public string Key { get; set; } = "";

        public string Title { get; set; } = "";

        public string? Description { get; set; }

        public string? DoneText { get; set; }

        public TimeSpan Duration { get; set; }

        public string ResultRoom { get; set; } = "";

        public int ResultStep { get; set; }

        /// <summary> Любой класс с данными — придёт в ResultRoom через GetData&lt;T&gt;() </summary>
        public object? Data { get; set; }

        /// <summary> true — в конце перевести в ResultRoom, даже если юзер ушёл в другой рум (настройки, оплата...) </summary>
        public bool ForceTransition { get; set; }

        public TimedActionRequest ResultIn<TRoom>(int step = 0) where TRoom : BaseRoom
        {
            ResultRoom = typeof(TRoom).Name;
            ResultStep = step;
            return this;
        }

        public TimedActionRequest ResultIn<TRoom>(Enum step) where TRoom : BaseRoom => ResultIn<TRoom>(Convert.ToInt32(step));
    }

    public class TimedActionRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, TimedActionModel>(contextFactory)
    {
        private static readonly ETimedActionStatus[] OpenStatuses = [ETimedActionStatus.Active, ETimedActionStatus.Ready];

        public Task<List<TimedActionModel>> GetDueAsync(DateTime now, int take, CancellationToken ct)
            => GetDbSet().AsNoTracking()
                .Where(x => x.Status == ETimedActionStatus.Active && x.NextTickAt != null && x.NextTickAt <= now)
                .OrderBy(x => x.NextTickAt)
                .Take(take)
                .ToListAsync(ct);

        public Task<TimedActionModel?> FindForUserAsync(long botUserId, long id, CancellationToken ct)
            => GetDbSet().AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && x.BotUserId == botUserId, ct);

        public Task<TimedActionModel?> FindOpenByKeyAsync(long botUserId, string key, CancellationToken ct)
            => GetDbSet().AsNoTracking()
                .Where(x => x.BotUserId == botUserId && x.Key == key && OpenStatuses.Contains(x.Status))
                .OrderByDescending(x => x.Id)
                .FirstOrDefaultAsync(ct);

        public Task<List<TimedActionModel>> GetOpenAsync(long botUserId, CancellationToken ct)
            => GetDbSet().AsNoTracking()
                .Where(x => x.BotUserId == botUserId && OpenStatuses.Contains(x.Status))
                .OrderBy(x => x.EndsAt)
                .ToListAsync(ct);

        /// <summary> Атомарно сменить статус (только если он сейчас from). false — кто-то успел раньше </summary>
        public async Task<bool> TryChangeStatusAsync(long id, ETimedActionStatus from, ETimedActionStatus to, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            var query = GetDbSet().Where(x => x.Id == id && x.Status == from);

            // закончилось / отменено — воркеру больше не нужно
            if (to is ETimedActionStatus.Ready or ETimedActionStatus.Cancelled)
            {
                return await query.ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, to)
                    .SetProperty(x => x.NextTickAt, (DateTime?)null)
                    .SetProperty(x => x.FinishedAt, now)
                    .SetProperty(x => x.UpdatedAt, now), ct) > 0;
            }

            return await query.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, to)
                .SetProperty(x => x.UpdatedAt, now), ct) > 0;
        }

        public Task SetProgressAsync(long id, int updatesCount, DateTime? lastUpdateAt, DateTime? nextTickAt, CancellationToken ct)
            => GetDbSet()
                .Where(x => x.Id == id && x.Status == ETimedActionStatus.Active)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.UpdatesCount, updatesCount)
                    .SetProperty(x => x.LastUpdateAt, lastUpdateAt)
                    .SetProperty(x => x.NextTickAt, nextTickAt)
                    .SetProperty(x => x.UpdatedAt, DateTime.UtcNow), ct);
    }
}
