using CoreBotEngine.Data.Repositories;

namespace CoreBotEngine.Data
{
    /// <summary>
    /// Сид. Выполняется один раз, факт выполнения пишется в bot_settings ключом "seed.ИмяКласса".
    /// Регистрация в боте: services.AddBotSeed&lt;MySeed&gt;()
    /// </summary>
    public interface IBotSeed
    {
        Task OnSeeding(IServiceProvider scopedProvider);
    }

    public class BotSeedService(IServiceProvider serviceProvider) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // ждём BdMigrationService
            await Task.Delay(3000, stoppingToken);

            for (int attempt = 1; attempt <= 20 && !stoppingToken.IsCancellationRequested; attempt++)
            {
                try
                {
                    await RunAsync();
                    return;
                }
                catch (Exception ex)
                {
                    Log.Warning("[Seeds] attempt {Attempt} failed: {Err}", attempt, ex.Message);
                    await Task.Delay(3000, stoppingToken);
                }
            }
        }

        private async Task RunAsync()
        {
            using var scope = serviceProvider.CreateScope();

            var settings = scope.ServiceProvider.GetRequiredService<BotSettingsRepository>();
            var seeds = scope.ServiceProvider.GetServices<IBotSeed>().ToList();

            foreach (var seed in seeds)
            {
                var key = "seed." + seed.GetType().Name;

                if (await settings.ExistsAsync(key))
                {
                    Log.Information("[Seeds] [ok] {Key}", key);
                    continue;
                }

                Log.Information("[Seeds] [running] {Key}", key);
                await seed.OnSeeding(scope.ServiceProvider);
                await settings.SetValueAsync(key, "True");
            }
        }
    }
}
