using CoreBotEngine.Commons;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using CoreBotEngine.Rooms;

namespace CoreBotEngine.TimedActions
{
    /// <summary>
    /// Действия по таймеру. Как устроено:
    ///  1. Рум вызывает StartTimedAction(request) — создаётся действие, юзер уходит в TimedActionRoom (экран ожидания).
    ///     Экран ожидания уходит как notify-сообщение (Response.AsNotify), кнопка "🔄 Обновить" — проверить вручную.
    ///  2. TimedActionWorker правит это сообщение: не чаще MinUpdateIntervalSeconds и не больше MaxAutoUpdates раз.
    ///     Если юзер ушёл в настройки/оплату — правится именно notify-сообщение, а не их экраны.
    ///  3. Время вышло: юзер всё ещё на экране ожидания (или ForceTransition) — переводим в ResultRoom с DataJson.
    ///     Иначе действие Ready, в сообщении "✅ Готово" + подсказка /timers — забрать можно позже.
    /// </summary>
    public class TimedActionService(
        TimedActionRepository repository,
        BotUserRepository users,
        BotSender sender,
        BotNotifier notifier,
        TimedActionsSettings settings)
    {
        private const int BatchSize = 50;

        public TimedActionsSettings Settings => settings;

        #region Запуск и поиск

        /// <summary> Запустить. Если у юзера уже есть открытое действие с таким Key — вернёт его, новое не создаётся </summary>
        public async Task<TimedActionModel> StartAsync(long botUserId, TimedActionRequest request, CancellationToken ct = default)
        {
            if (string.IsNullOrWhiteSpace(request.Key)) throw new ArgumentException("TimedActionRequest.Key is empty");
            if (string.IsNullOrWhiteSpace(request.ResultRoom)) throw new ArgumentException("TimedActionRequest.ResultRoom is empty — use .ResultIn<TRoom>()");

            var existing = await repository.FindOpenByKeyAsync(botUserId, request.Key, ct);
            if (existing != null) return existing;

            var now = DateTime.UtcNow;
            var duration = request.Duration > TimeSpan.Zero ? request.Duration : TimeSpan.FromSeconds(1);

            var action = new TimedActionModel
            {
                BotUserId = botUserId,
                Key = request.Key,
                Title = string.IsNullOrWhiteSpace(request.Title) ? "⏳ Выполняется" : request.Title,
                Description = request.Description,
                DoneText = request.DoneText,
                Status = ETimedActionStatus.Active,
                StartedAt = now,
                EndsAt = now + duration,
                ResultRoom = request.ResultRoom,
                ResultStep = request.ResultStep,
                DataJson = request.Data == null ? null : RoomData.Serialize(request.Data),
                ForceTransition = request.ForceTransition,
            };
            action.NextTickAt = ScheduleNext(action, now);

            await repository.CreateAsync(action);

            Log.Information("[Timed] #{Id} {Key} started for user #{UserId}, {Seconds}s -> {Room}",
                action.Id, action.Key, botUserId, duration.TotalSeconds, action.ResultRoom);

            return action;
        }

        public Task<TimedActionModel?> FindAsync(long botUserId, long actionId, CancellationToken ct = default)
            => repository.FindForUserAsync(botUserId, actionId, ct);

        /// <summary> Открытое (идёт или ждёт, когда заберут) действие юзера с таким ключом </summary>
        public Task<TimedActionModel?> FindOpenByKeyAsync(long botUserId, string key, CancellationToken ct = default)
            => repository.FindOpenByKeyAsync(botUserId, key, ct);

        /// <summary> Все открытые действия юзера, ближайшие к концу — первыми </summary>
        public Task<List<TimedActionModel>> GetOpenAsync(long botUserId, CancellationToken ct = default)
            => repository.GetOpenAsync(botUserId, ct);

        /// <summary> Что показать на экране ожидания без id: сначала готовое, потом ближайшее к концу </summary>
        public async Task<TimedActionModel?> GetCurrentAsync(long botUserId, CancellationToken ct = default)
        {
            var list = await repository.GetOpenAsync(botUserId, ct);
            var now = DateTime.UtcNow;
            return list.FirstOrDefault(x => x.Status == ETimedActionStatus.Ready || x.EndsAt <= now) ?? list.FirstOrDefault();
        }

        public Task<bool> CancelAsync(TimedActionModel action, CancellationToken ct = default)
            => repository.TryChangeStatusAsync(action.Id, action.Status, ETimedActionStatus.Cancelled, ct);

        #endregion

        #region Для экрана ожидания

        /// <summary> Юзер только что увидел прогресс (вход в рум, "Обновить") — следующее авто-обновление не раньше чем через интервал </summary>
        public async Task MarkShownAsync(TimedActionModel action, CancellationToken ct = default)
        {
            if (action.Status != ETimedActionStatus.Active) return;

            var now = DateTime.UtcNow;
            action.LastUpdateAt = now;
            action.NextTickAt = ScheduleNext(action, now);
            await repository.SetProgressAsync(action.Id, action.UpdatesCount, action.LastUpdateAt, action.NextTickAt, ct);
        }

        /// <summary>
        /// Забрать результат с экрана ожидания. true — можно переводить в ResultRoom (статус уже Claimed).
        /// Если время вышло, а воркер ещё не успел — завершает сам.
        /// </summary>
        public async Task<bool> TryClaimAsync(TimedActionModel action, BotUserModel user, CancellationToken ct = default)
        {
            if (action.Status == ETimedActionStatus.Active && action.EndsAt <= DateTime.UtcNow)
            {
                if (await repository.TryChangeStatusAsync(action.Id, ETimedActionStatus.Active, ETimedActionStatus.Ready, ct))
                {
                    action.Status = ETimedActionStatus.Ready;
                    await sender.NotifyAsync(user, RenderDone(action, withClaimHint: false), NotifySlots.TimedAction(action.Id), ct);
                }
                else
                {
                    var fresh = await repository.FindForUserAsync(user.Id, action.Id, ct);
                    if (fresh != null) action.Status = fresh.Status;
                }
            }

            if (action.Status != ETimedActionStatus.Ready) return false;

            if (!await repository.TryChangeStatusAsync(action.Id, ETimedActionStatus.Ready, ETimedActionStatus.Claimed, ct)) return false;

            action.Status = ETimedActionStatus.Claimed;
            Log.Information("[Timed] #{Id} {Key} claimed by user #{UserId} in room", action.Id, action.Key, user.Id);
            return true;
        }

        #endregion

        #region Тексты

        public string Render(TimedActionModel action, DateTime nowUtc)
        {
            if (action.Status != ETimedActionStatus.Active || action.EndsAt <= nowUtc) return RenderDone(action, withClaimHint: false);

            var total = (action.EndsAt - action.StartedAt).TotalSeconds;
            var passed = Math.Clamp((nowUtc - action.StartedAt).TotalSeconds, 0, total);

            var text = action.Title;
            if (!string.IsNullOrWhiteSpace(action.Description)) text += "\n" + action.Description;

            text += "\n\n" + BotFormat.ProgressBar(passed, total, settings.BarLength) + " " + BotFormat.Percent(passed, total)
                  + "\n⏳ Осталось: " + BotFormat.Duration(action.EndsAt - nowUtc);

            return text;
        }

        public string RenderDone(TimedActionModel action, bool withClaimHint)
        {
            var text = action.Title
                + "\n\n" + BotFormat.ProgressBar(1, 1, settings.BarLength) + " 100%"
                + "\n" + (string.IsNullOrWhiteSpace(action.DoneText) ? "✅ Готово!" : action.DoneText);

            if (withClaimHint && !string.IsNullOrWhiteSpace(settings.ClaimHint)) text += "\n\n" + settings.ClaimHint;

            return text;
        }

        #endregion

        #region Воркер

        /// <summary> Один проход воркера: авто-обновления и завершения. Вернёт, сколько действий обработано </summary>
        public async Task<int> ProcessDueAsync(CancellationToken ct)
        {
            var due = await repository.GetDueAsync(DateTime.UtcNow, BatchSize, ct);

            foreach (var action in due)
            {
                try
                {
                    if (action.EndsAt <= DateTime.UtcNow) await CompleteAsync(action, ct);
                    else await AutoUpdateAsync(action, ct);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    Log.Warning("[Timed] #{Id} {Key} tick failed: {Err}", action.Id, action.Key, ex.Message);

                    // чтобы не долбить каждую секунду упавшее действие
                    await repository.SetProgressAsync(action.Id, action.UpdatesCount, action.LastUpdateAt,
                        DateTime.UtcNow.AddSeconds(Math.Max(1, settings.MinUpdateIntervalSeconds)), ct);
                }
            }

            return due.Count;
        }

        private async Task AutoUpdateAsync(TimedActionModel action, CancellationToken ct)
        {
            var user = await users.GetCachedAsync(action.BotUserId);
            if (user == null || user.IsBlocked)
            {
                await repository.TryChangeStatusAsync(action.Id, ETimedActionStatus.Active, ETimedActionStatus.Cancelled, ct);
                return;
            }

            var now = DateTime.UtcNow;
            await sender.NotifyAsync(user, Render(action, now), NotifySlots.TimedAction(action.Id), ct);

            action.UpdatesCount++;
            action.LastUpdateAt = now;
            action.NextTickAt = ScheduleNext(action, now);
            await repository.SetProgressAsync(action.Id, action.UpdatesCount, action.LastUpdateAt, action.NextTickAt, ct);
        }

        private async Task CompleteAsync(TimedActionModel action, CancellationToken ct)
        {
            if (!await repository.TryChangeStatusAsync(action.Id, ETimedActionStatus.Active, ETimedActionStatus.Ready, ct)) return;
            action.Status = ETimedActionStatus.Ready;

            var user = await users.GetCachedAsync(action.BotUserId);
            if (user == null || user.IsBlocked) return;

            var slot = NotifySlots.TimedAction(action.Id);
            var transit = action.ForceTransition || IsWaitingFor(user, action.Id);

            await sender.NotifyAsync(user, RenderDone(action, withClaimHint: !transit), slot, ct);

            if (transit && await repository.TryChangeStatusAsync(action.Id, ETimedActionStatus.Ready, ETimedActionStatus.Claimed, ct))
            {
                var pushed = await notifier.PushRoomAsync(action.BotUserId, action.ResultRoom, action.ResultStep, notice: null,
                    onlyIf: u => action.ForceTransition || IsWaitingFor(u, action.Id), ct: ct, dataJson: action.DataJson);

                if (pushed)
                {
                    Log.Information("[Timed] #{Id} {Key} done, user #{UserId} -> {Room}", action.Id, action.Key, user.Id, action.ResultRoom);
                    return;
                }

                // юзер успел уйти — пусть заберёт позже
                await repository.TryChangeStatusAsync(action.Id, ETimedActionStatus.Claimed, ETimedActionStatus.Ready, ct);
                await sender.NotifyAsync(user, RenderDone(action, withClaimHint: true), slot, ct);
            }

            Log.Information("[Timed] #{Id} {Key} ready, user #{UserId} not on wait screen", action.Id, action.Key, user.Id);
        }

        /// <summary> Юзер сейчас на экране ожидания именно этого действия </summary>
        public static bool IsWaitingFor(BotUserModel user, long actionId)
            => user.Room == nameof(TimedActionRoom)
            && RoomData.Deserialize<TimedActionRoomData>(user.RoomDataJson)?.ActionId == actionId;

        /// <summary>
        /// Когда следующее авто-обновление: интервал = max(MinUpdateInterval, длительность / (MaxAutoUpdates + 1)),
        /// не раньше чем через MinUpdateInterval после последнего показа. Лимит исчерпан или до конца &lt; 1 с — сразу конец.
        /// </summary>
        public DateTime ScheduleNext(TimedActionModel action, DateTime nowUtc)
        {
            var maxUpdates = Math.Max(0, settings.MaxAutoUpdates);
            if (action.UpdatesCount >= maxUpdates) return action.EndsAt;

            var min = TimeSpan.FromSeconds(Math.Max(1, settings.MinUpdateIntervalSeconds));
            var duration = action.EndsAt - action.StartedAt;
            var interval = TimeSpan.FromTicks(Math.Max(min.Ticks, duration.Ticks / (maxUpdates + 1)));

            var planned = action.StartedAt + interval * (action.UpdatesCount + 1);
            var earliest = (action.LastUpdateAt ?? action.StartedAt) + min;

            var next = planned > earliest ? planned : earliest;
            if (next < nowUtc) next = nowUtc;

            return next >= action.EndsAt - TimeSpan.FromSeconds(1) ? action.EndsAt : next;
        }

        #endregion
    }

    /// <summary> Проверяет таймеры раз в TickMilliseconds </summary>
    public class TimedActionWorker(IServiceScopeFactory scopeFactory, TimedActionsSettings settings) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            // даём применить миграции при старте
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);

            var tick = TimeSpan.FromMilliseconds(Math.Clamp(settings.TickMilliseconds, 200, 10_000));

            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = scopeFactory.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<TimedActionService>().ProcessDueAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    Log.Error(ex, "[Timed] worker error");
                }

                await Task.Delay(tick, stoppingToken);
            }
        }
    }
}
