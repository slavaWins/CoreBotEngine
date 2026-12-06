using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;

namespace CoreBotEngine.Engine
{
    /// <summary>
    /// Бот может запретить напоминание конкретному юзеру (например, он выключил уведомления).
    /// Регистрация: services.AddReminderFilter&lt;MyFilter&gt;(). Несколько фильтров — нужны все true.
    /// </summary>
    public interface IBotReminderFilter
    {
        Task<bool> CanRemindAsync(BotUserModel user, CancellationToken ct);
    }

    /// <summary>
    /// Напоминание о боте (Bot:Reminder): юзер не заходил InactiveMinutes (по умолчанию 4 дня) — одно сообщение Text.
    /// Один раз за период неактивности (bot_users.ReminderSentAt). Заблокированным и тем, кого отсеял IBotReminderFilter, не шлём.
    /// </summary>
    public class BotReminderWorker(IServiceScopeFactory scopeFactory, BotNotifier notifier, ReminderSettings settings) : BackgroundService
    {
        private const int Batch = 50;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!settings.IsActive)
            {
                Log.Information("[Reminder] off");
                return;
            }

            Log.Information("[Reminder] on: after {Minutes} min of inactivity", settings.InactiveMinutes);

            // даём применить миграции при старте
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);

            var interval = TimeSpan.FromSeconds(Math.Clamp(settings.CheckIntervalSeconds, 30, 3600));
            var text = settings.Text.Replace("\\n", "\n");

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    var users = scope.ServiceProvider.GetRequiredService<BotUserRepository>();
                    var filters = scope.ServiceProvider.GetServices<IBotReminderFilter>().ToList();

                    var now = DateTime.UtcNow;
                    var due = await users.GetForReminderAsync(now.AddMinutes(-settings.InactiveMinutes), Batch, stoppingToken);

                    foreach (var user in due)
                    {
                        // отмечаем до отправки — чтобы не напомнить дважды, если отправка упадёт посередине
                        await users.MarkReminderSentAsync(user.Id, now, stoppingToken);

                        var allowed = true;
                        foreach (var f in filters)
                        {
                            if (!await f.CanRemindAsync(user, stoppingToken)) { allowed = false; break; }
                        }

                        if (!allowed) continue;

                        var ok = await notifier.SendTextAsync(user.Id, text, stoppingToken);
                        Log.Information("[Reminder] user #{UserId}: {Result}", user.Id, ok ? "sent" : "failed");
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "[Reminder] worker error");
                }

                await Task.Delay(interval, stoppingToken);
            }
        }
    }
}
