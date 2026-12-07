using CoreBotEngine.Engine;

namespace CoreBotEngine.Tests
{
    public class RoomRegistryTests
    {
        /// <summary> То же имя, что у рума движка — должен его заменить </summary>
        public class SupportRoom : BaseRoom
        {
            public override Task<BotResponse> HandleAsync() => Task.FromResult(Response);
        }

        public abstract class AbstractTestRoom : BaseRoom;

        [Fact]
        public void EngineRooms_AlwaysRegistered()
        {
            var registry = new RoomRegistry(new BotEngineOptions());

            Assert.Equal(typeof(CoreBotEngine.Rooms.TariffsRoom), registry.Get("TariffsRoom"));
            Assert.Equal(typeof(CoreBotEngine.Rooms.SupportRoom), registry.Get("SupportRoom"));
            Assert.False(registry.Exists("NoSuchRoom"));
            Assert.Null(registry.Get(null));
        }

        [Fact]
        public void BotRoom_OverridesEngineRoom()
        {
            var options = new BotEngineOptions();
            options.RoomAssemblies.Add(typeof(RoomRegistryTests).Assembly);

            var registry = new RoomRegistry(options);

            Assert.Equal(typeof(SupportRoom), registry.Get("SupportRoom"));
            Assert.Equal(typeof(CoreBotEngine.Rooms.TariffsRoom), registry.Get("TariffsRoom"));
            Assert.False(registry.Exists(nameof(AbstractTestRoom)));
        }
    }
}
