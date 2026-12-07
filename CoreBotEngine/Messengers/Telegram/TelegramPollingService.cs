using CoreBotEngine.Engine;
using Telegram.Bot;
using Telegram.Bot.Polling;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;

namespace CoreBotEngine.Messengers.Telegram
{
    /// <summary>
    /// Лонгпол через библиотеку (ReceiveAsync). Апдейты обрабатываются по очереди.
    /// Нет токена — не стартует.
    /// </summary>
    public class TelegramPollingService(TelegramClient client, BotUpdateDispatcher dispatcher) : BackgroundService, IUpdateHandler
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            if (!client.IsEnabled)
            {
                Log.Information("[Telegram] token not set — polling disabled");
                return;
            }

            await Task.Yield();

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // если когда-то ставили вебхук — поллинг не получит апдейты
                    await client.Bot.DeleteWebhook(cancellationToken: stoppingToken);

                    var me = await client.Bot.GetMe(stoppingToken);
                    client.SetMe(me.Id, me.Username);
                    Log.Information("[Telegram] polling started as @{Name}", me.Username);

                    await client.Bot.ReceiveAsync(this, new ReceiverOptions
                    {
                        AllowedUpdates = [UpdateType.Message, UpdateType.CallbackQuery],
                    }, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "[Telegram] polling stopped, restart in 5s");
                    await Task.Delay(5000, stoppingToken);
                }
            }
        }

        public async Task HandleUpdateAsync(ITelegramBotClient bot, Update update, CancellationToken cancellationToken)
        {
            var msg = TelegramClient.Map(update, client.BotId);
            if (msg == null) return;

            if (msg.CallbackId != null)
            {
                try { await bot.AnswerCallbackQuery(msg.CallbackId, cancellationToken: cancellationToken); }
                catch (Exception ex) when (ex is not OperationCanceledException) { Log.Warning("[Telegram] answerCallback: {Err}", ex.Message); }
            }

            await dispatcher.DispatchAsync(msg, cancellationToken);
        }

        public async Task HandleErrorAsync(ITelegramBotClient bot, Exception exception, HandleErrorSource source, CancellationToken cancellationToken)
        {
            Log.Warning("[Telegram] {Source}: {Err}", source, exception.Message);

            // сеть отвалилась — не долбим API
            if (source == HandleErrorSource.PollingError)
            {
                try { await Task.Delay(3000, cancellationToken); }
                catch (OperationCanceledException) { }
            }
        }
    }
}
