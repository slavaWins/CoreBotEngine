namespace CoreBotEngine.Payments
{
    /// <summary>
    /// Опрашивает платёжки без вебхуков (IPollingPaymentProvider, например Т-Банк):
    /// неоплаченные платежи проверяются каждые PollInterval, оплаченные сразу дают подписку и сообщение юзеру.
    /// Бот при этом может быть полностью закрыт снаружи — нужны только исходящие запросы к банку.
    /// </summary>
    public class PaymentPollingWorker(IServiceScopeFactory scopeFactory) : BackgroundService
    {
        private const int BatchSize = 50;
        private static readonly TimeSpan IdleDelay = TimeSpan.FromMinutes(1);

        private readonly Dictionary<string, DateTime> _nextRun = new();

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                var delay = IdleDelay;

                try
                {
                    delay = await TickAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "[Payments] polling worker error");
                }

                await Task.Delay(delay, stoppingToken);
            }
        }

        /// <summary> Один проход. Возвращает, сколько ждать до следующего </summary>
        private async Task<TimeSpan> TickAsync(CancellationToken ct)
        {
            using var scope = scopeFactory.CreateScope();
            var sp = scope.ServiceProvider;

            var providers = sp.GetServices<IPaymentProvider>()
                .OfType<IPollingPaymentProvider>()
                .Where(p => p.IsEnabled)
                .ToList();

            if (providers.Count == 0) return IdleDelay;

            var service = sp.GetRequiredService<PaymentService>();
            var now = DateTime.UtcNow;

            foreach (var provider in providers)
            {
                if (_nextRun.TryGetValue(provider.Key, out var next) && next > now) continue;
                _nextRun[provider.Key] = now + provider.PollInterval;

                var list = await service.GetPaymentsToPollAsync(provider, BatchSize, ct);

                foreach (var payment in list)
                {
                    try
                    {
                        await service.PollAsync(payment, provider, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        Log.Warning("[Payments] poll #{Id} at {Provider} failed: {Err}", payment.Id, provider.Key, ex.Message);
                    }
                }
            }

            var soonest = providers.Min(p => _nextRun[p.Key]) - DateTime.UtcNow;
            return soonest < TimeSpan.FromSeconds(1) ? TimeSpan.FromSeconds(1) : soonest;
        }
    }
}
