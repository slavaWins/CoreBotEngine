using CoreBotEngine.Analytics;
using CoreBotEngine.Engine;
using CoreBotEngine.Payments.VkDonut;
using System.Threading.Channels;
using VkNet.Model;
using VkNet.Utils.BotsLongPoll;

namespace CoreBotEngine.Messengers.Vk
{
    /// <summary>
    /// Bots Long Poll через VkNet (BotsLongPollUpdatesHandler). В сообществе должно быть включено:
    /// Управление -> Работа с API -> Long Poll API: Включён, типы событий: "Входящее сообщение" и "Действие с сообщением"
    /// (для Bot:Payments:VkDonut — ещё все события "VK Донат");
    /// Сообщения -> Сообщения сообщества: Включены; Настройки для бота -> Возможности ботов: Включены.
    /// Ключ доступа с правами: управление сообществом, сообщения, фотографии, документы.
    /// </summary>
    public class VkLongPollService(VkClient client, VkSettings settings, BotUpdateDispatcher dispatcher, AnalyticsService analytics,
        VkDonutDispatcher donut) : BackgroundService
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
            var queue = Channel.CreateUnbounded<Func<CancellationToken, Task>>(new UnboundedChannelOptions { SingleReader = true });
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
                                // Не сообщения (донаты и т.п.) — по сырому json: VkNet знает не все типы событий
                                var type = item.RawUpdate?["type"]?.ToString() ?? "";
                                if (type.Length > 0 && !type.StartsWith("message_", StringComparison.Ordinal))
                                {
                                    if (donut.IsEnabled)
                                    {
                                        var json = item.RawUpdate!.ToString();
                                        queue.Writer.TryWrite(t => donut.DispatchAsync(json, t));
                                    }
                                    continue;
                                }

                                // нажата inline-кнопка (callback)
                                if (type == "message_event")
                                {
                                    var click = VkClient.MapCallback(item.RawUpdate!.ToString());
                                    if (click != null)
                                    {
                                        _ = client.AnswerCallbackAsync(click, stoppingToken); // сразу, не дожидаясь очереди
                                        queue.Writer.TryWrite(t => dispatcher.DispatchAsync(click, t));
                                    }
                                    continue;
                                }

                                BotIncomingMessage? msg = null;
                                if (item.Exception != null)
                                {
                                    // VkNet не знает какое-то поле (обычно во вложениях) — разбираем сами нужное
                                    msg = type == "message_new" && item.RawUpdate != null
                                        ? VkClient.MapRaw(item.RawUpdate.ToString(), groupId)
                                        : null;
                                    Log.Warning("[VK] can't parse update, fallback {Fallback}: {Err}",
                                        msg != null ? "ok" : "failed", item.Exception.Message);
                                    if (msg == null) continue;
                                }
                                else if (item.Update?.Instance is MessageNew messageNew)
                                {
                                    msg = VkClient.Map(messageNew, groupId);
                                }

                                if (msg != null)
                                {
                                    long.TryParse(item.RawUpdate?["object"]?["message"]?["date"]?.ToString(), out var sentUnix);
                                    var receivedAt = DateTimeOffset.UtcNow;
                                    queue.Writer.TryWrite(t => HandleMessageAsync(msg, sentUnix, receivedAt, t));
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

        private const double SlowSeconds = 3;

        /// <summary> Обработать сообщение. Если юзер ждал долго — в лог, на каком этапе: ВК отдал поздно, стояло в очереди или долго отвечали </summary>
        private async Task HandleMessageAsync(BotIncomingMessage msg, long sentUnix, DateTimeOffset receivedAt, CancellationToken ct)
        {
            var startedAt = DateTimeOffset.UtcNow;
            await dispatcher.DispatchAsync(msg, ct);

            var delivery = sentUnix > 0 ? (receivedAt - DateTimeOffset.FromUnixTimeSeconds(sentUnix)).TotalSeconds : 0;
            var inQueue = (startedAt - receivedAt).TotalSeconds;
            var handling = (DateTimeOffset.UtcNow - startedAt).TotalSeconds;

            if (delivery + inQueue + handling < SlowSeconds) return;

            Log.Warning("[VK] медленный ответ юзеру {UserId}: доставка из ВК {Delivery:0.0} с, очередь {Queue:0.0} с, обработка и отправка {Handling:0.0} с",
                msg.UserId, delivery, inQueue, handling);
        }

        private static async Task ConsumeAsync(ChannelReader<Func<CancellationToken, Task>> reader, CancellationToken ct)
        {
            await foreach (var handle in reader.ReadAllAsync(ct))
            {
                await handle(ct);
            }
        }
    }
}
