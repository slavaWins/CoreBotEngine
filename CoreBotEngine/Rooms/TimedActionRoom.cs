using CoreBotEngine.Engine;
using CoreBotEngine.TimedActions;

namespace CoreBotEngine.Rooms
{
    public class TimedActionRoomData
    {
        public long ActionId { get; set; }
    }

    /// <summary>
    /// Экран ожидания действия по таймеру: прогресс + "🔄 Обновить". Сюда ведут StartTimedAction(...), /timers и
    /// кнопка из AddTimedActionsButtonAsync(). Когда время выйдет — юзера переведут в ResultRoom действия.
    /// Можно переопределить в боте классом с тем же именем (TimedActionRoom).
    /// </summary>
    public class TimedActionRoom(TimedActionService timed) : BaseRoom
    {
        public const string RefreshAction = "core.timed.refresh";

        public override async Task<BotResponse> HandleAsync()
        {
            var data = GetData<TimedActionRoomData>();

            var action = data.ActionId > 0 ? await timed.FindAsync(User.Id, data.ActionId, Ct) : null;

            // это уже забрали/отменили — покажем следующее открытое, если есть
            if (action == null || action.Status is ETimedActionStatus.Claimed or ETimedActionStatus.Cancelled)
            {
                action = await timed.GetCurrentAsync(User.Id, Ct);
            }

            if (action == null)
            {
                SetText("⏳ Сейчас ничего не выполняется.");
                AddButton("🏠 На главную", BotActions.Home);
                return Response;
            }

            if (data.ActionId != action.Id) SetData(new TimedActionRoomData { ActionId = action.Id });

            if (await timed.TryClaimAsync(action, User, Ct))
            {
                return await SetRoomRaw(action.ResultRoom, action.ResultStep, action.DataJson);
            }

            SetText(timed.Render(action, DateTime.UtcNow));
            AddButton("🔄 Обновить", RefreshAction);
            AddButton("🏠 На главную", BotActions.Home);

            // этот экран — notify-сообщение действия: дальше воркер правит именно его
            Response.AsNotify(NotifySlots.TimedAction(action.Id));
            await timed.MarkShownAsync(action, Ct);

            return Response;
        }
    }
}
