using CoreBotEngine.Engine;

namespace CoreBotEngine.Payments
{
    /// <summary> Раз в 5 минут закрывает истёкшие подписки и пишет юзеру </summary>
    public class SubscriptionExpireWorker(IServiceScopeFactory scopeFactory, BotNotifier notifier, TariffCatalog tariffs) : BackgroundService
    {
        private static readonly TimeSpan Interval = TimeSpan.FromMinutes(5);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(20), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var subscriptions = scope.ServiceProvider.GetRequiredService<SubscriptionService>();

                    var expired = await subscriptions.ExpireOutdatedAsync(stoppingToken);

                    foreach (var sub in expired)
                    {
                        Log.Information("[Subscriptions] sub #{Id} of user #{UserId} expired", sub.Id, sub.BotUserId);

                        await notifier.SendTextAsync(sub.BotUserId,
                            $"⌛ Подписка «{tariffs.Title(sub.TariffKey)}» закончилась.\nОформить снова можно в меню «💳 Подписка».",
                            stoppingToken);
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "[Subscriptions] expire worker error");
                }

                await Task.Delay(Interval, stoppingToken);
            }
        }
    }
}
