using CoreBotEngine.Data;
using CoreBotEngine.Engine;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;

namespace CoreBotEngine.Tests
{
    public class TestBotContext(DbContextOptions<TestBotContext> options) : BotEngineContextBase(options);

    /// <summary>
    /// БД в памяти, у каждого теста своя. EF InMemory не умеет ExecuteUpdate/ExecuteDelete и не проверяет
    /// уникальные индексы — код, который на них держится (AnalyticsRepository, статусы таймеров), так не проверить.
    /// </summary>
    public class TestDb : IDbContextFactory<BotEngineContextBase>
    {
        private readonly DbContextOptions<TestBotContext> _options = new DbContextOptionsBuilder<TestBotContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString(), new InMemoryDatabaseRoot())
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options;

        /// <summary> Кэш выключен: сервисы всегда читают из БД </summary>
        public BotPlayerCache NoCache { get; } = new(new BotCacheSettings { Enabled = false });

        public BotEngineContextBase CreateDbContext() => new TestBotContext(_options);

        public async Task<T> AddAsync<T>(T entity) where T : class
        {
            await using var db = CreateDbContext();
            db.Add(entity);
            await db.SaveChangesAsync();
            return entity;
        }

        /// <summary> Прочитать таблицу новым контекстом — то, что реально сохранено </summary>
        public async Task<List<T>> AllAsync<T>() where T : class
        {
            await using var db = CreateDbContext();
            return await db.Set<T>().AsNoTracking().ToListAsync();
        }
    }
}
