using CoreBotEngine.Analytics;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Engine;
using CoreBotEngine.Saves;
using CoreBotEngine.TimedActions;
using Winscore;
using Winscore.Services.SiteSettings;

namespace CoreBotEngine.Data
{
    /// <summary>
    /// Базовый контекст движка. Бот наследует свой ApplicationContext от него и добавляет свои таблицы.
    /// Миграции живут в проекте бота.
    /// Таблицы с префиксом bot_, чтобы не пересекаться с другими сервисами в той же базе.
    /// </summary>
    public abstract class BotEngineContextBase : ApplicationContextBaseCommon
    {
        protected BotEngineContextBase(DbContextOptions options)
            : base(options)
        {

        }

        public DbSet<BotUserModel> bot_users { get; set; } = null!;
        public DbSet<SubscriptionModel> bot_subscriptions { get; set; } = null!;
        public DbSet<PaymentModel> bot_payments { get; set; } = null!;
        public DbSet<SettingsModel> bot_settings { get; set; } = null!;
        public DbSet<BotEventModel> bot_events { get; set; } = null!;
        public DbSet<AnalyticsModel> bot_analytics { get; set; } = null!;
        public DbSet<PlayerSaveModel> bot_player_saves { get; set; } = null!;
        public DbSet<TimedActionModel> bot_timed_actions { get; set; } = null!;
        public DbSet<BotNotifyMessageModel> bot_notify_messages { get; set; } = null!;

        /// <summary> После сохранения переносим изменения юзеров/подписок/сейвов в BotPlayerCache </summary>
        public override int SaveChanges(bool acceptAllChangesOnSuccess)
        {
            var changes = BotPlayerCache.Current?.Collect(this);
            var result = base.SaveChanges(acceptAllChangesOnSuccess);
            changes?.Apply();
            return result;
        }

        public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
        {
            var changes = BotPlayerCache.Current?.Collect(this);
            var result = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            changes?.Apply();
            return result;
        }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<PaymentModel>().Property(x => x.Amount).HasPrecision(12, 2);
            modelBuilder.Entity<SettingsModel>().HasIndex(x => x.Key).IsUnique();
        }
    }

    /// <summary> Чтобы репозитории движка работали с любым контекстом бота </summary>
    internal sealed class BotEngineContextFactoryAdapter<TContext>(IDbContextFactory<TContext> inner)
        : IDbContextFactory<BotEngineContextBase>
        where TContext : BotEngineContextBase
    {
        public BotEngineContextBase CreateDbContext() => inner.CreateDbContext();
    }
}
