using CoreBotEngine.Commons;

namespace CoreBotEngine.Analytics
{
    /// <summary> Ключи аналитики, которые пишет сам движок </summary>
    public static class AnalyticsKeys
    {
        /// <summary> Новый игрок </summary>
        public const string UserReg = "user.reg";

        /// <summary> Игрок был раньше и зашёл в новый день. Один раз на игрока в день </summary>
        public const string UserBackDay = "user.back.day";

        /// <summary> Long poll ВК упал и перезапускается </summary>
        public const string VkLongPollRestart = "vk.longpoll.restart";
    }

    /// <summary> Метрика в отчёте админки: ключ и название </summary>
    public record AnalyticsMetric(string Key, string Title);

    /// <summary>
    /// Аналитика по событиям: analytics.Increment("user.reg") — прибавить к счётчику за сегодня.
    /// Счётчики копятся в памяти, AnalyticsWorker раз в 10 секунд сбрасывает их в bot_analytics (и при остановке бота).
    /// Запрос: await analytics.GetAsync("user.reg", days: 30).
    /// </summary>
    public class AnalyticsService(IServiceScopeFactory scopeFactory)
    {
        public const int MaxKeyLength = 64;

        private readonly object _gate = new();
        private readonly SemaphoreSlim _flushLock = new(1, 1);
        private Dictionary<(string Key, DateOnly Day), long> _pending = new();

        /// <summary> Прибавить к счётчику за сегодня. В БД не ходит и не падает — можно звать где угодно </summary>
        public void Increment(string key, long value = 1)
        {
            key = (key ?? "").Trim();
            if (key.Length == 0 || value == 0) return;
            if (key.Length > MaxKeyLength) key = key[..MaxKeyLength];

            AddPending(key, BotTime.LocalToday, value);
        }

        /// <summary> Счётчик по дням за последние days дней, включая сегодня. Дней без событий в списке нет </summary>
        public Task<List<AnalyticsModel>> GetAsync(string key, int days, CancellationToken ct = default)
            => GetAsync(key, BotTime.LocalToday.AddDays(1 - Math.Max(1, days)), BotTime.LocalToday, ct);

        /// <summary> Счётчик по дням за период, from и to включительно </summary>
        public async Task<List<AnalyticsModel>> GetAsync(string key, DateOnly from, DateOnly to, CancellationToken ct = default)
            => await LoadAsync(key, from, to, ct);

        /// <summary> Все ключи за последние days дней, включая сегодня </summary>
        public Task<List<AnalyticsModel>> GetAllAsync(int days, CancellationToken ct = default)
            => LoadAsync(null, BotTime.LocalToday.AddDays(1 - Math.Max(1, days)), BotTime.LocalToday, ct);

        private async Task<List<AnalyticsModel>> LoadAsync(string? key, DateOnly from, DateOnly to, CancellationToken ct)
        {
            await FlushAsync(); // чтобы последние события тоже попали в ответ

            using var scope = scopeFactory.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<AnalyticsRepository>().GetAsync(key, from, to, ct);
        }

        /// <summary> Сбросить накопленное в БД. БД недоступна — счётчики остаются в памяти до следующего раза </summary>
        public async Task FlushAsync()
        {
            await _flushLock.WaitAsync();
            try
            {
                Dictionary<(string Key, DateOnly Day), long> batch;
                lock (_gate)
                {
                    if (_pending.Count == 0) return;
                    batch = _pending;
                    _pending = new();
                }

                var saved = new HashSet<(string Key, DateOnly Day)>();
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var repo = scope.ServiceProvider.GetRequiredService<AnalyticsRepository>();

                    foreach (var (id, value) in batch)
                    {
                        await repo.AddAsync(id.Key, id.Day, value);
                        saved.Add(id);
                    }
                }
                catch (Exception ex)
                {
                    Log.Warning("[Analytics] flush failed, will retry: {Err}", ex.Message);

                    foreach (var (id, value) in batch)
                    {
                        if (!saved.Contains(id)) AddPending(id.Key, id.Day, value);
                    }
                }
            }
            finally
            {
                _flushLock.Release();
            }
        }

        private void AddPending(string key, DateOnly day, long value)
        {
            lock (_gate)
            {
                _pending[(key, day)] = _pending.GetValueOrDefault((key, day)) + value;
            }
        }
    }

    /// <summary> Раз в 10 секунд сбрасывает счётчики в БД. При остановке бота — последний раз </summary>
    public class AnalyticsWorker(AnalyticsService analytics) : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromSeconds(10);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            try
            {
                while (true)
                {
                    await Task.Delay(Interval, stoppingToken);
                    await analytics.FlushAsync();
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                await analytics.FlushAsync();
            }
        }
    }
}
