using CoreBotEngine.Analytics;
using CoreBotEngine.Engine;
using System.Threading.Channels;
using VkNet.Model;
using VkNet.Utils.BotsLongPoll;

namespace CoreBotEngine.Messengers.Vk
{
    /// <summary>
    /// Bots Long Poll через VkNet (BotsLongPollUpdatesHandler). В сообществе должно быть включено:
    /// Управление -> Работа с API -> Long Poll API: Включён, тип событий: "Входящее сообщение";
    /// Сообщения -> Сообщения сообщества: Включены; Настройки для бота -> Возможности ботов: Включены.
    /// Ключ доступа с правами: управление сообществом, сообщения, фотографии, документы.
    /// </summary>
    public class VkLongPollService(VkClient client, VkSettings settings, BotUpdateDispatcher dispatcher, AnalyticsService analytics) : BackgroundService
    {
        private const int MaxErrorsInRow = 3;

        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!client.IsEnabled)
            {
                Log.Information("[VK] token not set — long poll disabled");
                return;
            }

            await Task.Yield();

            // VkNet отдаёт апдейты синхронным колбэком — складываем в очередь и обрабатываем по одному
            var queue = Channel.CreateUnbounded<BotIncomingMessage>(new UnboundedChannelOptions { SingleReader = true });
            var consumer = ConsumeAsync(queue.Reader, stoppingToken);

            while (!stoppingToken.IsCancellationRequested)
            {
                // VkNet при ошибке сам крутит цикл без паузы — останавливаем его своим токеном
                using var runCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                int errorsInRow = 0;
                bool accessDenied = false;

                try
                {
                    await client.EnsureAuthorizedAsync(stoppingToken);
                    var groupId = await client.GetGroupIdAsync(stoppingToken);

                    var handler = new BotsLongPollUpdatesHandler(new BotsLongPollUpdatesHandlerParams(client.Api, groupId)
                    {
                        WaitTimeout = settings.PollWaitSeconds,
                        OnUpdates = e =>
                        {
                            errorsInRow = 0;

                            foreach (var item in e.Updates)
                            {
                                if (item.Exception != null)
                                {
                                    Log.Warning("[VK] can't parse update: {Err}", item.Exception.Message);
                                    continue;
                                }

                                if (item.Update?.Instance is MessageNew messageNew)
                                {
                                    var msg = VkClient.Map(messageNew, groupId);
                                    if (msg != null) queue.Writer.TryWrite(msg);
                                }
                            }
                        },
                        OnException = ex =>
                        {
                            if (IsAccessError(ex))
                            {
                                accessDenied = true;
                                runCts.Cancel();
                                return;
                            }

                            Log.Error(ex, "[VK] long poll error");
                            if (++errorsInRow >= MaxErrorsInRow) runCts.Cancel();
                        },
                        OnWarn = ex => Log.Warning("[VK] long poll: {Err}", ex.Message),
                    });

                    Log.Information("[VK] long poll started, group {GroupId}", groupId);
                    await handler.RunAsync(runCts.Token);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (OperationCanceledException)
                {
                    // остановили сами из OnException
                }
                catch (Exception ex) when (IsAccessError(ex))
                {
                    accessDenied = true;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "[VK] long poll stopped");
                }

                if (stoppingToken.IsCancellationRequested) break;
                analytics.Increment(AnalyticsKeys.VkLongPollRestart);

                var delay = TimeSpan.FromSeconds(10);
                if (accessDenied)
                {
                    delay = TimeSpan.FromMinutes(1);
                    Log.Error("[VK] Нет доступа к Long Poll. Перевыпусти ключ сообщества с правами: " +
                              "«Управление сообществом», «Сообщения сообщества», «Фотографии», «Документы». " +
                              "И проверь, что Long Poll API включён. Повтор через 1 мин");
                }
                else
                {
                    Log.Information("[VK] restart long poll in {Delay}s", delay.TotalSeconds);
                }

                try { await Task.Delay(delay, stoppingToken); }
                catch (OperationCanceledException) { break; }
            }

            queue.Writer.TryComplete();
            try { await consumer; } catch (OperationCanceledException) { }
        }

        private static bool IsAccessError(Exception ex) =>
            ex is VkNet.Exception.AccessDeniedException or VkNet.Exception.UserAuthorizationFailException
            || (ex.InnerException != null && IsAccessError(ex.InnerException));

        private async Task ConsumeAsync(ChannelReader<BotIncomingMessage> reader, CancellationToken ct)
        {
            await foreach (var msg in reader.ReadAllAsync(ct))
            {
                await dispatcher.DispatchAsync(msg, ct);
            }
        }
    }
}
