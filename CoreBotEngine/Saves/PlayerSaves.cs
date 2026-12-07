using CoreBotEngine.Data;
using CoreBotEngine.Engine;
using System.Text.Json;
using Winscore.Contracts;
using Winscore.Repositories;

namespace CoreBotEngine.Saves
{
    /// <summary>
    /// Базовый сейв игрока. Бот наследует свой контракт и кладёт туда что угодно:
    ///   public class PlayerSaveContract : BasePlayerSaveContract { public long Coins { get; set; } }
    /// Хранится JSON-ом в bot_player_saves — новые поля добавляются без миграций.
    /// Новое поле в старом сейве получит значение по умолчанию из инициализатора.
    /// </summary>
    public class BasePlayerSaveContract
    {
        /// <summary> id юзера (bot_users.id) </summary>
        public long UserId { get; set; }
    }

    [Index(nameof(BotUserId), IsUnique = true)]
    public class PlayerSaveModel : IBaseModel
    {
        public long Id { get; set; }

        public long BotUserId { get; set; }

        /// <summary> Сам сейв, JSON (text — чтобы сравнение "изменился ли" было по точной строке) </summary>
        public string Json { get; set; } = "{}";

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }

    public class PlayerSaveRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, PlayerSaveModel>(contextFactory)
    {
        public Task<string?> GetJsonAsync(long botUserId) =>
            GetDbSet().AsNoTracking().Where(x => x.BotUserId == botUserId).Select(x => x.Json).FirstOrDefaultAsync();

        public async Task UpsertAsync(long botUserId, string json)
        {
            var row = await GetDbSet().FirstOrDefaultAsync(x => x.BotUserId == botUserId);

            if (row == null)
            {
                await CreateAsync(new PlayerSaveModel { BotUserId = botUserId, Json = json });
                return;
            }

            row.Json = json;
            await UpdateAsync(row);
        }
    }

    /// <summary>
    /// Сейвы на время обработки одного сообщения (scoped).
    /// Загружаются при первом обращении, сохраняются движком после ответа рума — только если что-то поменялось.
    /// Если рум упал с ошибкой — изменения не сохраняются.
    /// Вне румов (воркеры, контроллеры): GetAsync, поменять, FlushAsync.
    /// </summary>
    public class PlayerSaveService(PlayerSaveRepository repository, BotPlayerCache cache)
    {
        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNameCaseInsensitive = true,
        };

        private readonly Dictionary<long, Entry> _loaded = new();

        private sealed class Entry
        {
            public required BasePlayerSaveContract Save { get; init; }
            public required string OriginalJson { get; set; }
        }

        public async Task<TSave> GetAsync<TSave>(long botUserId) where TSave : BasePlayerSaveContract, new()
        {
            if (_loaded.TryGetValue(botUserId, out var entry))
            {
                return entry.Save as TSave
                    ?? throw new InvalidOperationException(
                        $"Save of user #{botUserId} already loaded as {entry.Save.GetType().Name}, requested {typeof(TSave).Name}");
            }

            // JSON сейва — через кэш (BotPlayerCache), после FlushAsync он обновляется сам
            if (!cache.TryGetSaveJson(botUserId, out var json))
            {
                var version = cache.Version(botUserId);
                json = await repository.GetJsonAsync(botUserId);
                cache.PutLoadedSaveJson(botUserId, json, version);
            }

            TSave? save = null;
            if (!string.IsNullOrWhiteSpace(json))
            {
                try { save = JsonSerializer.Deserialize<TSave>(json, JsonOptions); }
                catch (Exception ex) { Log.Error(ex, "[Saves] broken save of user #{UserId}, starting fresh", botUserId); }
            }

            save ??= new TSave();
            save.UserId = botUserId;

            // новый сейв: OriginalJson пустой -> при Flush создастся строка
            _loaded[botUserId] = new Entry { Save = save, OriginalJson = json ?? "" };
            return save;
        }

        /// <summary> Сохранить изменённые сейвы. Движок вызывает сам после каждого сообщения </summary>
        public async Task FlushAsync()
        {
            foreach (var (userId, entry) in _loaded)
            {
                var json = JsonSerializer.Serialize(entry.Save, entry.Save.GetType(), JsonOptions);
                if (json == entry.OriginalJson) continue;

                await repository.UpsertAsync(userId, json);
                entry.OriginalJson = json;
            }
        }
    }
}
