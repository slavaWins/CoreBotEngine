using CoreBotEngine.Admin;
using CoreBotEngine.Ai;
using CoreBotEngine.Analytics;
using CoreBotEngine.Images;
using CoreBotEngine.Commons;
using CoreBotEngine.Configs;
using CoreBotEngine.Data;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Engine;
using CoreBotEngine.Messengers;
using CoreBotEngine.Messengers.Telegram;
using CoreBotEngine.Messengers.Vk;
using CoreBotEngine.Payments;
using CoreBotEngine.Payments.Tinkoff;
using CoreBotEngine.Payments.VkDonut;
using CoreBotEngine.Profile;
using CoreBotEngine.Saves;
using CoreBotEngine.Support;
using CoreBotEngine.TimedActions;
using Serilog.Events;

namespace CoreBotEngine
{
    public static class BotEngineRegistration
    {
        /// <summary>
        /// Подключить движок к боту. Вызывать в ProgramBuilder.AddServices():
        ///   builder.Services.AddBotEngine&lt;ApplicationContext&gt;(builder.Configuration, o => o.HomeRoom = typeof(HomeRoom));
        /// </summary>
        public static IServiceCollection AddBotEngine<TContext>(this IServiceCollection services, IConfiguration configuration, Action<BotEngineOptions> configure)
            where TContext : BotEngineContextBase
        {
            ConfigureConsoleLogger(configuration);

            var settings = configuration.GetSection("Bot").Get<BotEngineSettings>() ?? new BotEngineSettings();
            BotTime.UtcOffsetHours = settings.UtcOffsetHours;

            var options = new BotEngineOptions();
            configure(options);

            if (options.HomeRoom == null || !typeof(BaseRoom).IsAssignableFrom(options.HomeRoom))
            {
                throw new InvalidOperationException("BotEngineOptions.HomeRoom must be set to a BaseRoom type");
            }

            if (!options.RoomAssemblies.Contains(options.HomeRoom.Assembly))
            {
                options.RoomAssemblies.Insert(0, options.HomeRoom.Assembly);
            }

            services.AddSingleton(settings);
            services.AddSingleton(settings.Telegram);
            services.AddSingleton(settings.Vk);
            services.AddSingleton(settings.Moderation);
            services.AddSingleton(settings.Profile);
            services.AddSingleton(settings.Notify);
            services.AddSingleton(settings.TimedActions);
            services.AddSingleton(settings.Reminder);
            services.AddSingleton(settings.LocalTime);
            services.AddSingleton(options);
            services.AddSingleton<RoomRegistry>();
            services.AddSingleton<TariffCatalog>();

            // Короткий кэш игрока (юзер, подписка, сейв). Static — для хука SaveChanges в контексте БД
            var playerCache = new BotPlayerCache(settings.Cache);
            BotPlayerCache.Current = playerCache;
            services.AddSingleton(settings.Cache);
            services.AddSingleton(playerCache);

            // БД: репозитории движка работают через базовый контекст
            services.AddSingleton<IDbContextFactory<BotEngineContextBase>>(sp =>
                new BotEngineContextFactoryAdapter<TContext>(sp.GetRequiredService<IDbContextFactory<TContext>>()));

            services.AddScoped<BotUserRepository>();
            services.AddScoped<SubscriptionRepository>();
            services.AddScoped<PaymentRepository>();
            services.AddScoped<BotSettingsRepository>();
            services.AddScoped<BotEventRepository>();
            services.AddScoped<PlayerSaveRepository>();
            services.AddScoped<PlayerSaveService>();
            services.AddScoped<BotNotifyMessageRepository>();

            // Транспорты: Telegram.Bot и VkNet
            services.AddHttpClient(); // загрузка файлов в ВК
            services.AddSingleton<TelegramClient>();
            services.AddSingleton<VkClient>();
            services.AddSingleton<IMessengerClient>(sp => sp.GetRequiredService<TelegramClient>());
            services.AddSingleton<IMessengerClient>(sp => sp.GetRequiredService<VkClient>());
            services.AddSingleton<MessengerHub>();

            // Движок
            services.AddSingleton<BotUpdateDispatcher>();
            services.AddSingleton<BotNotifier>();
            services.AddSingleton<NotifyMessageStore>();
            services.AddScoped<BotEngine>();
            services.AddScoped<BotSender>();
            services.AddScoped<GroupChatHandler>();
            services.AddScoped<SupportService>();

            // Действия по таймеру (открыть ящик, ремонт...) + notify-сообщения с прогрессом
            services.AddScoped<TimedActionRepository>();
            services.AddScoped<TimedActionService>();

            // Подписки и оплаты
            services.AddScoped<SubscriptionService>();
            services.AddScoped<PaymentService>();
            services.AddPaymentProvider<TestPaymentProvider>();

            // Т-Банк: свой HttpClient с доверием к сертификатам Минцифры, статус — опросом (PaymentPollingWorker)
            services.AddSingleton(settings.Payments.Tinkoff);
            services.AddSingleton<TinkoffCertificates>();
            services.AddSingleton<TinkoffClient>();
            services.AddHttpClient(TinkoffClient.HttpName, c => c.Timeout = TimeSpan.FromSeconds(30))
                .ConfigurePrimaryHttpMessageHandler(sp =>
                {
                    var certs = sp.GetRequiredService<TinkoffCertificates>();
                    var handler = new SocketsHttpHandler();
                    handler.SslOptions.RemoteCertificateValidationCallback = certs.Validate;
                    return handler;
                });
            services.AddPaymentProvider<TinkoffPaymentProvider>();

            // VK Донат: оплаты приходят событиями в VkLongPollService
            services.AddSingleton(settings.Payments.VkDonut);
            services.AddSingleton<VkDonutJournal>();
            services.AddSingleton<VkDonutDispatcher>();
            services.AddScoped<VkDonutService>();
            services.AddPaymentProvider<VkDonutRegularProvider>();
            services.AddPaymentProvider<VkDonutOneTimeProvider>();

            services.AddScoped<AdminStatsService>();

            // Аналитика: analytics.Increment("user.reg") -> bot_analytics
            services.AddSingleton<AnalyticsService>();
            services.AddScoped<AnalyticsRepository>();
            services.AddScoped<AnalyticsReport>();

            // AI (proxyapi.ru) и склейка картинок
            services.AddSingleton(settings.Ai);
            services.AddHttpClient(AiModelService.HttpName, c => c.Timeout = TimeSpan.FromSeconds(settings.Ai.TimeoutSeconds));
            services.AddSingleton<AiModelService>();
            services.AddSingleton<ContentModerationService>();
            services.AddScoped<ProfileService>();
            services.AddSingleton<ImageComposer>();

            // Фоновые. AnalyticsWorker — первым: останавливаются в обратном порядке, и он сохранит события остальных
            services.AddHostedService<AnalyticsWorker>();
            services.AddHostedService<TelegramPollingService>();
            services.AddHostedService<VkLongPollService>();
            services.AddHostedService<SubscriptionExpireWorker>();
            services.AddHostedService<PaymentPollingWorker>();
            services.AddHostedService<TimedActionWorker>();
            services.AddHostedService<BotSeedService>();
            services.AddHostedService<BotReminderWorker>();
            services.AddHostedService<AdminStartupNotifier>();

            Log.Information("[BotEngine] payments: test {Test}, tinkoff {Tinkoff}, vk donut regular {VkRegular}, one-time {VkOneTime}",
                settings.Payments.TestEnabled ? "on" : "off",
                settings.Payments.Tinkoff.IsConfigured ? settings.Payments.Tinkoff.Mode : settings.Payments.Tinkoff.Enabled ? "НЕ НАСТРОЕН (нет ключей)" : "off",
                settings.Payments.VkDonut.IsRegularActive ? "on" : "off",
                settings.Payments.VkDonut.IsOneTimeActive ? "on" : "off");

            Log.Information("[BotEngine] player cache: {Cache}",
                settings.Cache.Enabled ? $"on, {settings.Cache.PlayerSeconds} s (max {settings.Cache.MaxSeconds} s)" : "off");

            Log.Information("[BotEngine] home room: {Home}, tariffs: {Tariffs}, admins TG: {TgAdmins}, VK: {VkAdmins}, AI: {Ai}",
                options.HomeRoom.Name,
                string.Join(", ", settings.Tariffs.Select(x => x.Key)),
                settings.Admins.Telegram.Count, settings.Admins.Vk.Count,
                string.IsNullOrWhiteSpace(settings.Ai.ApiKey) ? "off" : settings.Ai.Model + " / fast " + settings.Ai.FastModel);

            return services;
        }

        /// <summary> Подключить платёжную систему </summary>
        public static IServiceCollection AddPaymentProvider<TProvider>(this IServiceCollection services)
            where TProvider : class, IPaymentProvider
        {
            services.AddScoped<IPaymentProvider, TProvider>();
            return services;
        }

        /// <summary> Фильтр напоминаний о боте: кому из неактивных можно напомнить (Bot:Reminder) </summary>
        public static IServiceCollection AddReminderFilter<TFilter>(this IServiceCollection services)
            where TFilter : class, IBotReminderFilter
        {
            services.AddScoped<IBotReminderFilter, TFilter>();
            return services;
        }

        /// <summary> Подключить сид (выполнится один раз) </summary>
        public static IServiceCollection AddBotSeed<TSeed>(this IServiceCollection services)
            where TSeed : class, IBotSeed
        {
            services.AddScoped<IBotSeed, TSeed>();
            return services;
        }

        /// <summary>
        /// ELK выключен (KIBANA_ENABLED=false) — тогда Winscore логгер не настраивает и Log.* уходит в никуда.
        /// Пишем в консоль, чтобы было видно в docker logs.
        /// </summary>
        private static void ConfigureConsoleLogger(IConfiguration configuration)
        {
            if (configuration.GetValue<bool>("KIBANA_ENABLED")) return;

            Log.Logger = new LoggerConfiguration()
                .MinimumLevel.Information()
                .MinimumLevel.Override("Microsoft", LogEventLevel.Warning)
                .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
                .MinimumLevel.Override("VkNet", LogEventLevel.Warning)
                .WriteTo.Console()
                .CreateLogger();
        }
    }
}
