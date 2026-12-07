using CoreBotEngine.Data;
using Winscore.Repositories;

namespace CoreBotEngine.Analytics
{
    public class AnalyticsRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, AnalyticsModel>(contextFactory)
    {
        /// <summary> Прибавить к счётчику дня (нет строки — создать) </summary>
        public async Task AddAsync(string key, DateOnly day, long value)
        {
            if (await TryUpdateAsync(key, day, value)) return;

            try
            {
                await CreateAsync(new AnalyticsModel { Key = key, Day = day, Value = value });
            }
            catch (Exception)
            {
                // строку только что создал другой экземпляр бота — прибавляем к ней
                GetDbContext().ChangeTracker.Clear();
                if (!await TryUpdateAsync(key, day, value)) throw;
            }
            finally
            {
                GetDbContext().ChangeTracker.Clear();
            }
        }

        private async Task<bool> TryUpdateAsync(string key, DateOnly day, long value)
            => await GetDbSet().Where(x => x.Key == key && x.Day == day)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.Value, x => x.Value + value)) > 0;

        /// <summary> Счётчики по дням, from и to включительно. key = null — все ключи </summary>
        public Task<List<AnalyticsModel>> GetAsync(string? key, DateOnly from, DateOnly to, CancellationToken ct = default)
            => GetDbSet().AsNoTracking()
                .Where(x => (key == null || x.Key == key) && x.Day >= from && x.Day <= to)
                .OrderBy(x => x.Day)
                .ToListAsync(ct);
    }
}
