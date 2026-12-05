using System.Reflection;

namespace CoreBotEngine.Engine
{
    public class BotEngineOptions
    {
        /// <summary> Главный рум бота — сюда ведут /start, "На главную" и падения </summary>
        public Type? HomeRoom { get; set; }

        /// <summary> Сборки с румами. Сборка движка добавляется последней, так что бот может переопределить рум движка классом с тем же именем </summary>
        public List<Assembly> RoomAssemblies { get; } = new();
    }

    /// <summary> Имя класса рума -> тип </summary>
    public class RoomRegistry
    {
        private readonly Dictionary<string, Type> _rooms = new(StringComparer.Ordinal);

        public RoomRegistry(BotEngineOptions options)
        {
            var assemblies = options.RoomAssemblies.ToList();
            assemblies.Add(typeof(RoomRegistry).Assembly);

            foreach (var asm in assemblies.Distinct())
            {
                foreach (var type in asm.GetTypes())
                {
                    if (!type.IsClass || type.IsAbstract || !typeof(BaseRoom).IsAssignableFrom(type)) continue;

                    if (_rooms.ContainsKey(type.Name))
                    {
                        Log.Information("[Rooms] {Room} from {Asm} skipped — overridden", type.Name, asm.GetName().Name);
                        continue;
                    }

                    _rooms[type.Name] = type;
                }
            }

            Log.Information("[Rooms] registered: {Rooms}", string.Join(", ", _rooms.Keys));
        }

        public Type? Get(string? name) => name != null && _rooms.TryGetValue(name, out var t) ? t : null;

        public bool Exists(string? name) => name != null && _rooms.ContainsKey(name);
    }
}
