using CoreBotEngine.Configs;
using CoreBotEngine.Messengers;

namespace CoreBotEngine.Admin
{
    /// <summary>
    /// "✅ Бот запущен" админам (Bot:Admins) после старта приложения. Сначала в ТГ; в ВК — только если в ТГ
    /// никому не доставлено (выключен, нет админов, ошибка). Выключается Bot:Admins:NotifyOnStart = false.
    /// Админ должен хоть раз написать боту. БД не нужна: в личке id чата = id юзера и в ТГ, и в ВК.
    /// </summary>
    public class AdminStartupNotifier(
        BotEngineSettings settings,
        MessengerHub hub,
        IConfiguration configuration,
        IHostApplicationLifetime lifetime) : BackgroundService
    {
        private const int Attempts = 3;
        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!settings.Admins.NotifyOnStart) return;

            try
            {
                // ждём полного старта: если приложение упало при запуске, писать "запущен" нельзя
                var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
                await started.Task.WaitAsync(stoppingToken);

                var text = BuildText();

                if (await SendToAdminsAsync(EMessenger.Telegram, settings.Admins.Telegram, text, stoppingToken)) return;
                if (await SendToAdminsAsync(EMessenger.Vk, settings.Admins.Vk, text, stoppingToken)) return;

                Log.Warning("[Startup] no admin was notified — check Bot:Admins, admin must write to the bot first");
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // бот останавливают
            }
            catch (Exception ex)
            {
                // уведомление не должно ронять бота
                Log.Error(ex, "[Startup] admin notify failed");
            }
        }

        private string BuildText()
        {
            return "✅ Бот запущен";
        }

        /// <returns> true — доставлено хотя бы одному админу </returns>
        private async Task<bool> SendToAdminsAsync(EMessenger messenger, IEnumerable<string> adminIds, string text, CancellationToken ct)
        {
            var client = hub.Get(messenger);
            if (!client.IsEnabled) return false;

            var left = adminIds.Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
            var delivered = 0;

            // сразу после старта сервера сети может ещё не быть — пробуем несколько раз
            for (var attempt = 1; left.Count > 0; attempt++)
            {
                foreach (var id in left.ToList())
                {
                    try
                    {
                        await client.SendAsync(id, new BotOutgoingMessage { Text = text }, ct);
                        left.Remove(id);
                        delivered++;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        Log.Warning("[Startup] {Messenger} admin {Id}, attempt {Attempt}: {Err}", messenger, id, attempt, ex.Message);
                    }
                }

                if (left.Count == 0 || attempt >= Attempts) break;
                await Task.Delay(RetryDelay, ct);
            }

            if (delivered > 0) Log.Information("[Startup] {Messenger}: {Count} admins notified", messenger, delivered);
            return delivered > 0;
        }
    }
}
