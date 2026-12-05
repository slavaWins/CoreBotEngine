using CoreBotEngine.Data.Models;
using CoreBotEngine.Messengers;
using Winscore.Repositories;
using Winscore.Services.SiteSettings;

namespace CoreBotEngine.Data.Repositories
{

    public class BotUserRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, BotUserModel>(contextFactory)
    {
        public Task<BotUserModel?> FindAsync(EMessenger messenger, string externalId, CancellationToken ct = default)
            => GetDbSet().FirstOrDefaultAsync(x => x.Messenger == messenger && x.ExternalId == externalId, ct);

        /// <summary> Логин занят другим юзером (логины хранятся в нижнем регистре) </summary>
        public Task<bool> IsLoginTakenAsync(string login, long exceptUserId, CancellationToken ct = default)
            => GetDbSet().AsNoTracking().AnyAsync(x => x.Login == login && x.Id != exceptUserId, ct);

        public Task<BotUserModel?> FindByLoginAsync(string login, CancellationToken ct = default)
            => GetDbSet().FirstOrDefaultAsync(x => x.Login == login.Trim().ToLower(), ct);

        /// <summary> Найти юзера по входящему сообщению или зарегать нового </summary>
        public async Task<(BotUserModel User, bool IsNew)> FindOrCreateAsync(
            BotIncomingMessage msg, IMessengerClient client, string homeRoom, CancellationToken ct = default)
        {
            var user = await FindAsync(msg.Messenger, msg.UserId, ct);

            if (user != null)
            {
                user.ChatId = msg.ChatId;
                if (!string.IsNullOrWhiteSpace(msg.UserName)) user.UserName = msg.UserName;
                return (user, false);
            }

            user = new BotUserModel
            {
                Messenger = msg.Messenger,
                ExternalId = msg.UserId,
                ChatId = msg.ChatId,
                FirstName = msg.FirstName,
                LastName = msg.LastName,
                UserName = msg.UserName,
                Room = homeRoom,
                RoomStep = 0,
                LastActivityAt = DateTime.UtcNow,
            };

            if (string.IsNullOrWhiteSpace(user.FirstName))
            {
                try { user.FirstName = await client.GetUserNameAsync(msg.UserId, ct); }
                catch (Exception ex) { Log.Warning("[Users] can't load name: {Err}", ex.Message); }
            }

            try
            {
                await CreateAsync(user);
                Log.Information("[Users] new {Messenger} user {ExternalId} -> #{Id}", user.Messenger, user.ExternalId, user.Id);
                return (user, true);
            }
            catch (Exception)
            {
                // Гонка: два сообщения подряд от нового юзера
                GetDbContext().ChangeTracker.Clear();
                var again = await FindAsync(msg.Messenger, msg.UserId, ct);
                if (again == null) throw;
                return (again, false);
            }
        }
    }

    public class SubscriptionRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, SubscriptionModel>(contextFactory)
    {
    }

    public class PaymentRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, PaymentModel>(contextFactory)
    {
    }

    public class BotMessageLogRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, BotMessageLogModel>(contextFactory)
    {
        public async Task LogAsync(BotUserModel user, EMessageDirection direction, string? text, string? action)
        {
            try
            {
                text ??= "";
                if (text.Length > 2000) text = text[..2000];
                if (action != null && action.Length > 256) action = action[..256];

                await CreateAsync(new BotMessageLogModel
                {
                    BotUserId = user.Id,
                    Messenger = user.Messenger,
                    Direction = direction,
                    Text = text,
                    Action = string.IsNullOrEmpty(action) ? null : action,
                });

                // лог не держим в трекере, он только растёт
                GetDbContext().ChangeTracker.Clear();
            }
            catch (Exception ex)
            {
                Log.Warning("[MessageLog] {Err}", ex.Message);
            }
        }
    }

    public class BotEventRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, BotEventModel>(contextFactory)
    {
        /// <summary> Записать событие, если у юзера его ещё не было </summary>
        public async Task TrackOnceAsync(long botUserId, string key)
        {
            try
            {
                if (await GetDbSet().AnyAsync(x => x.BotUserId == botUserId && x.Key == key)) return;

                await CreateAsync(new BotEventModel { BotUserId = botUserId, Key = key });
            }
            catch (Exception ex)
            {
                // дубль из-за гонки или проблема с БД — аналитика не должна ломать бота
                Log.Warning("[Events] {Key} for #{UserId}: {Err}", key, botUserId, ex.Message);
            }
            finally
            {
                GetDbContext().ChangeTracker.Clear();
            }
        }
    }

    /// <summary> Key-value настройки бота в таблице bot_settings (удобно править через Directus) </summary>
    public class BotSettingsRepository(IDbContextFactory<BotEngineContextBase> contextFactory)
        : BaseRepositoryDi<BotEngineContextBase, SettingsModel>(contextFactory)
    {
        public async Task<string> GetValueAsync(string key, string defaultValue = "")
        {
            var row = await GetDbSet().AsNoTracking().FirstOrDefaultAsync(x => x.Key == key);
            return row?.Val ?? defaultValue;
        }

        public async Task<int> GetIntAsync(string key, int defaultValue)
        {
            var val = await GetValueAsync(key, "");
            return int.TryParse(val, out var r) ? r : defaultValue;
        }

        public Task<bool> ExistsAsync(string key) => GetDbSet().AnyAsync(x => x.Key == key);

        public async Task SetValueAsync(string key, string value)
        {
            var row = await GetDbSet().FirstOrDefaultAsync(x => x.Key == key);
            if (row == null)
            {
                await CreateAsync(new SettingsModel { Key = key, Val = value });
                return;
            }

            row.Val = value;
            await UpdateAsync(row);
        }
    }
}
