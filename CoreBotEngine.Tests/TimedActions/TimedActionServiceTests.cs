using CoreBotEngine.Data.Models;
using CoreBotEngine.Engine;
using CoreBotEngine.Rooms;
using CoreBotEngine.TimedActions;

namespace CoreBotEngine.Tests
{
    /// <summary> Расписание обновлений и тексты — без БД и мессенджеров </summary>
    public class TimedActionServiceTests
    {
        private static readonly DateTime Start = new(2026, 1, 15, 10, 0, 0, DateTimeKind.Utc);

        // раз в 3 секунды, не больше 6 обновлений
        private static readonly TimedActionService Service = new(null!, null!, null!, null!, new TimedActionsSettings());

        private static DateTime At(double seconds) => Start.AddSeconds(seconds);

        private static TimedActionModel Action(int seconds) => new()
        {
            Id = 1,
            Title = "📦 Открываем ящик",
            StartedAt = Start,
            EndsAt = At(seconds),
        };

        #region ScheduleNext

        [Fact]
        public void Schedule_SpreadsUpdatesOverDuration() =>
            Assert.Equal(At(10), Service.ScheduleNext(Action(70), Start)); // 70 с / (6 + 1)

        [Fact]
        public void Schedule_NotMoreOftenThanMinInterval() =>
            Assert.Equal(At(3), Service.ScheduleNext(Action(7), Start));

        [Fact]
        public void Schedule_LimitReached_GoesToEnd()
        {
            var action = Action(70);
            action.UpdatesCount = 6;
            Assert.Equal(action.EndsAt, Service.ScheduleNext(action, At(60)));
        }

        [Fact]
        public void Schedule_LessThanSecondToEnd_GoesToEnd()
        {
            var action = Action(7);
            action.UpdatesCount = 1;
            action.LastUpdateAt = At(3);
            Assert.Equal(action.EndsAt, Service.ScheduleNext(action, At(3))); // по плану 6-я секунда
        }

        [Fact]
        public void Schedule_AfterManualRefresh_WaitsMinInterval()
        {
            var action = Action(70);
            action.LastUpdateAt = At(9);
            Assert.Equal(At(12), Service.ScheduleNext(action, At(9)));
        }

        [Fact]
        public void Schedule_NeverInPast() => Assert.Equal(At(30), Service.ScheduleNext(Action(70), At(30)));

        #endregion

        #region Тексты

        [Fact]
        public void Render_Progress()
        {
            var action = Action(10);
            action.Description = "Деревянный";

            Assert.Equal("📦 Открываем ящик\nДеревянный\n\n🟩🟩🟩🟩🟩⬜⬜⬜⬜⬜ 50%\n⏳ Осталось: 5 с", Service.Render(action, At(5)));
        }

        [Fact]
        public void Render_TimeIsUp_ShowsDone()
        {
            var text = Service.Render(Action(10), At(10));
            Assert.Contains("100%", text);
            Assert.EndsWith("✅ Готово!", text);
        }

        [Fact]
        public void RenderDone_CustomTextAndHint()
        {
            var action = Action(10);
            action.DoneText = "Ящик открыт";

            Assert.EndsWith("\nЯщик открыт", Service.RenderDone(action, withClaimHint: false));
            Assert.EndsWith("/timers", Service.RenderDone(action, withClaimHint: true));
        }

        #endregion

        [Fact]
        public void IsWaitingFor_OnlyThisActionOnWaitScreen()
        {
            var user = new BotUserModel
            {
                Room = nameof(TimedActionRoom),
                RoomDataJson = RoomData.Serialize(new TimedActionRoomData { ActionId = 5 }),
            };

            Assert.True(TimedActionService.IsWaitingFor(user, 5));
            Assert.False(TimedActionService.IsWaitingFor(user, 6));

            user.Room = nameof(AccountRoom);
            Assert.False(TimedActionService.IsWaitingFor(user, 5));
        }

        [Fact]
        public async Task Start_WithoutKeyOrRoom_Throws()
        {
            await Assert.ThrowsAsync<ArgumentException>(() => Service.StartAsync(1, new TimedActionRequest().ResultIn<AccountRoom>()));
            await Assert.ThrowsAsync<ArgumentException>(() => Service.StartAsync(1, new TimedActionRequest { Key = "chest" }));
        }

        [Fact]
        public void ResultIn_SetsRoomAndStep()
        {
            var request = new TimedActionRequest().ResultIn<TariffsRoom>(TariffsSteps.waiting);
            Assert.Equal("TariffsRoom", request.ResultRoom);
            Assert.Equal((int)TariffsSteps.waiting, request.ResultStep);
        }
    }
}
