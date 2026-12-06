using System.Collections.Concurrent;
using System.Reflection;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;
using CoreBotEngine.Saves;

namespace CoreBotEngine.Engine
{
    /// <summary> Секция Bot:Cache — короткий кэш данных игрока в памяти </summary>
    public class BotCacheSettings
    {
        public bool Enabled { get; set; } = true;

        /// <summary> Сколько секунд держать данные игрока без обращений (каждое обращение продлевает) </summary>
        public int PlayerSeconds { get; set; } = 120;

        /// <summary>
        /// Не дольше стольких секунд с загрузки из БД, даже если игрок активен —
        /// чтобы подтянулись правки мимо бота (Directus, SQL)
        /// </summary>
        public int MaxSeconds { get; set; } = 600;
    }

    /// <summary>
    /// Кэш игрока в памяти процесса: строка bot_users, активная подписка, JSON сейва.
    /// Пока юзер жмёт кнопки, они не грузятся из БД на каждое сообщение.
    ///
    /// Сам обновляется при любом SaveChanges через EF (хук в BotEngineContextBase):
    ///  - юзер: изменённые поля переносятся в кэш;
    ///  - подписка: кэш подписки сбрасывается;
    ///  - сейв: кладётся новый JSON.
    /// Мимо EF (SQL, ExecuteUpdate, Directus, другой процесс) — вызвать Clean(userId) / CleanPlayerCache() в руме.
    /// Кэш на один процесс: если бот запущен в нескольких экземплярах — выключить (Bot:Cache:Enabled=false).
    /// Отдаёт копии: рум может менять объект как хочет, в кэш попадёт только то, что сохранено в БД.
    /// </summary>
    public sealed class BotPlayerCache
    {
        /// <summary> Для хука в контексте БД (контекст создаётся фабрикой EF, DI туда не достаёт) </summary>
        internal static BotPlayerCache? Current { get; set; }

        private sealed class Entry<T>(T value, DateTime now)
        {
            public T Value = value;
            public DateTime LoadedAt = now;
            public DateTime TouchedAt = now;
        }

        private readonly BotCacheSettings _settings;
        private readonly ConcurrentDictionary<long, Entry<BotUserModel>> _users = new();
        private readonly ConcurrentDictionary<(EMessenger, string), long> _userIds = new();
        private readonly ConcurrentDictionary<long, Entry<SubscriptionModel?>> _subs = new();
        private readonly ConcurrentDictionary<long, Entry<string?>> _saves = new();

        /// <summary>
        /// Версия данных игрока: растёт при каждом сбросе. Загрузка из БД кладёт результат в кэш,
        /// только если версия не изменилась, пока шёл запрос (иначе можно закэшировать устаревшее)
        /// </summary>
        private readonly ConcurrentDictionary<long, long> _versions = new();

        private long _lastSweepTicks = DateTime.UtcNow.Ticks;

        private static readonly Func<object, object> ShallowCopy = (Func<object, object>)Delegate.CreateDelegate(
            typeof(Func<object, object>),
            typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic)!);

        public BotPlayerCache(BotCacheSettings settings)
        {
            _settings = settings;
        }

        public bool Enabled => _settings.Enabled;

        public int UsersCount => _users.Count;

        #region Сброс

        /// <summary> Сбросить всё по игроку (bot_users.id): юзер, подписка, сейв </summary>
        public void Clean(long botUserId)
        {
            Bump(botUserId);
            _users.TryRemove(botUserId, out _);
            _subs.TryRemove(botUserId, out _);
            _saves.TryRemove(botUserId, out _);

            foreach (var kv in _userIds)
            {
                if (kv.Value == botUserId) _userIds.TryRemove(kv.Key, out _);
            }
        }

        /// <summary> Сбросить только подписку игрока </summary>
        public void CleanSubscription(long botUserId)
        {
            Bump(botUserId);
            _subs.TryRemove(botUserId, out _);
        }

        /// <summary> Сбросить весь кэш (например, после массовой правки в БД) </summary>
        public void CleanAll()
        {
            foreach (var id in _versions.Keys) Bump(id);
            _users.Clear();
            _userIds.Clear();
            _subs.Clear();
            _saves.Clear();
        }

        /// <summary> Текущая версия — взять ДО запроса в БД и передать в Put*Loaded </summary>
        public long Version(long botUserId) => _versions.TryGetValue(botUserId, out var v) ? v : 0;

        private void Bump(long botUserId) => _versions.AddOrUpdate(botUserId, 1, (_, v) => v + 1);

        #endregion

        #region Юзер

        public bool TryGetUserId(EMessenger messenger, string externalId, out long botUserId)
        {
            botUserId = 0;
            return Enabled && _userIds.TryGetValue((messenger, externalId), out botUserId);
        }

        /// <summary> Копия юзера из кэша (не отслеживается EF — репозиторий сам делает Attach) </summary>
        public bool TryGetUser(long botUserId, out BotUserModel user)
        {
            user = null!;
            if (!Enabled || !_users.TryGetValue(botUserId, out var e)) return false;

            lock (e)
            {
                if (!Touch(e)) return false;
                user = Copy(e.Value);
                return true;
            }
        }

        /// <summary> Юзер только что загружен из БД </summary>
        public void PutLoadedUser(BotUserModel user, long version)
        {
            if (!Enabled || user.Id == 0 || Version(user.Id) != version) return;

            _users[user.Id] = new Entry<BotUserModel>(Copy(user), DateTime.UtcNow);
            _userIds[(user.Messenger, user.ExternalId)] = user.Id;
            SweepIfNeeded();
        }

        #endregion

        #region Подписка

        /// <summary> Активная подписка из кэша (sub == null — подписки нет, и это тоже закэшировано) </summary>
        public bool TryGetSubscription(long botUserId, out SubscriptionModel? sub)
        {
            sub = null;
            if (!Enabled || !_subs.TryGetValue(botUserId, out var e)) return false;

            lock (e)
            {
                if (!Touch(e)) return false;

                // истекла по времени, пока лежала в кэше — значит активной нет (SubscriptionExpireWorker закроет)
                if (e.Value != null && e.Value.PaidUntil > DateTime.UtcNow) sub = Copy(e.Value);
                return true;
            }
        }

        public void PutLoadedSubscription(long botUserId, SubscriptionModel? sub, long version)
        {
            if (!Enabled || Version(botUserId) != version) return;

            _subs[botUserId] = new Entry<SubscriptionModel?>(sub == null ? null : Copy(sub), DateTime.UtcNow);
            SweepIfNeeded();
        }

        #endregion

        #region Сейв

        /// <summary> JSON сейва из кэша (null — сейва ещё нет) </summary>
        public bool TryGetSaveJson(long botUserId, out string? json)
        {
            json = null;
            if (!Enabled || !_saves.TryGetValue(botUserId, out var e)) return false;

            lock (e)
            {
                if (!Touch(e)) return false;
                json = e.Value;
                return true;
            }
        }

        public void PutLoadedSaveJson(long botUserId, string? json, long version)
        {
            if (!Enabled || Version(botUserId) != version) return;

            _saves[botUserId] = new Entry<string?>(json, DateTime.UtcNow);
            SweepIfNeeded();
        }

        #endregion

        #region Хук SaveChanges

        /// <summary> Что поменялось в контексте — собрать ДО сохранения (после него EF сбросит состояния) </summary>
        internal Changes? Collect(DbContext context)
        {
            if (!Enabled) return null;

            if (context.ChangeTracker.AutoDetectChangesEnabled) context.ChangeTracker.DetectChanges();

            List<Action>? actions = null;

            foreach (var entry in context.ChangeTracker.Entries())
            {
                if (entry.State is not (EntityState.Added or EntityState.Modified or EntityState.Deleted)) continue;

                var state = entry.State;
                Action? action = null;

                switch (entry.Entity)
                {
                    case BotUserModel user:
                        if (state == EntityState.Modified)
                        {
                            var modified = entry.Properties
                                .Where(p => p.IsModified && p.Metadata.PropertyInfo != null)
                                .Select(p => (Prop: p.Metadata.PropertyInfo!, Value: p.CurrentValue))
                                .ToList();
                            action = () => ApplyUserModified(user, modified);
                        }
                        else if (state == EntityState.Added)
                        {
                            // id появится после сохранения
                            action = () => PutLoadedUser(user, Version(user.Id));
                        }
                        else
                        {
                            action = () => Clean(user.Id);
                        }
                        break;

                    case SubscriptionModel sub:
                        action = () => CleanSubscription(sub.BotUserId);
                        break;

                    case PlayerSaveModel save:
                        if (state == EntityState.Deleted)
                        {
                            action = () => { Bump(save.BotUserId); _saves.TryRemove(save.BotUserId, out _); };
                        }
                        else
                        {
                            var json = save.Json;
                            action = () => PutSavedJson(save.BotUserId, json);
                        }
                        break;
                }

                if (action != null) (actions ??= new()).Add(action);
            }

            return actions == null ? null : new Changes(actions);
        }

        internal sealed class Changes(List<Action> actions)
        {
            /// <summary> Вызвать после успешного SaveChanges </summary>
            public void Apply()
            {
                foreach (var a in actions)
                {
                    try { a(); }
                    catch (Exception ex) { Log.Warning("[Cache] apply change failed: {Err}", ex.Message); }
                }
            }
        }

        /// <summary>
        /// Переносим в кэш только изменённые поля — как и в БД ушли только они.
        /// Так параллельная правка другого поля (воркер, другой scope) не затрётся устаревшей копией.
        /// </summary>
        private void ApplyUserModified(BotUserModel user, List<(PropertyInfo Prop, object? Value)> modified)
        {
            if (!_users.TryGetValue(user.Id, out var e))
            {
                // в кэше нет — пусть следующая загрузка идёт из БД, а начатые параллельно не кэшируют старое
                Bump(user.Id);
                return;
            }

            lock (e)
            {
                foreach (var (prop, value) in modified)
                {
                    if (prop.CanWrite) prop.SetValue(e.Value, value);
                }

                e.TouchedAt = DateTime.UtcNow;
            }

            _userIds[(user.Messenger, user.ExternalId)] = user.Id;
        }

        private void PutSavedJson(long botUserId, string json)
        {
            var now = DateTime.UtcNow;
            _saves.AddOrUpdate(botUserId,
                _ => new Entry<string?>(json, now),
                (_, e) =>
                {
                    lock (e)
                    {
                        e.Value = json;
                        e.TouchedAt = now;
                    }
                    return e;
                });
        }

        #endregion

        #region Время жизни

        private bool IsAlive<T>(Entry<T> e, DateTime now) =>
            now - e.TouchedAt < TimeSpan.FromSeconds(_settings.PlayerSeconds)
            && now - e.LoadedAt < TimeSpan.FromSeconds(_settings.MaxSeconds);

        private bool Touch<T>(Entry<T> e)
        {
            var now = DateTime.UtcNow;
            if (!IsAlive(e, now)) return false;
            e.TouchedAt = now;
            return true;
        }

        /// <summary> Раз в минуту выкидываем протухшее, чтобы память не росла </summary>
        private void SweepIfNeeded()
        {
            var now = DateTime.UtcNow;
            var last = Interlocked.Read(ref _lastSweepTicks);
            if (now.Ticks - last < TimeSpan.TicksPerMinute) return;
            if (Interlocked.CompareExchange(ref _lastSweepTicks, now.Ticks, last) != last) return;

            foreach (var kv in _users) if (!IsAlive(kv.Value, now)) _users.TryRemove(kv.Key, out _);
            foreach (var kv in _subs) if (!IsAlive(kv.Value, now)) _subs.TryRemove(kv.Key, out _);
            foreach (var kv in _saves) if (!IsAlive(kv.Value, now)) _saves.TryRemove(kv.Key, out _);
            foreach (var kv in _userIds) if (!_users.ContainsKey(kv.Value)) _userIds.TryRemove(kv.Key, out _);
        }

        #endregion

        private static T Copy<T>(T value) where T : class => (T)ShallowCopy(value);
    }
}
