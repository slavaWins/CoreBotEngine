using CoreBotEngine.Analytics;
using CoreBotEngine.Commons;
using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using CoreBotEngine.Messengers;
using CoreBotEngine.Payments;
using CoreBotEngine.Rooms;
using CoreBotEngine.Saves;
using CoreBotEngine.TimedActions;

namespace CoreBotEngine.Engine
{
    /// <summary>
    /// Обработка одного входящего сообщения (аналог BotController.Message):
    /// юзер -> action -> глобальные команды -> текущий рум -> ответ -> сохранить -> отправить
    /// </summary>
    public class BotEngine(
        IServiceProvider serviceProvider,
        BotEngineSettings settings,
        BotEngineOptions options,
        RoomRegistry rooms,
        TariffCatalog tariffs,
        BotUserRepository users,
        AnalyticsService analytics,
        BotEventRepository events,
        PlayerSaveService saves,
        BotNotifier notifier,
        SubscriptionService subscriptions,
        MessengerHub hub,
        BotSender sender,
        TimedActionService timedActions,
        NotifyMessageStore notifyStore,
        BotPlayerCache playerCache)
    {
        public string HomeRoomName => options.HomeRoom!.Name;

        internal SubscriptionService Subscriptions => subscriptions;

        internal BotEventRepository Events => events;

        internal PlayerSaveService Saves => saves;

        internal BotSender Sender => sender;

        internal TimedActionService TimedActions => timedActions;

        internal BotPlayerCache PlayerCache => playerCache;

        public async Task ProcessAsync(BotIncomingMessage msg, CancellationToken ct)
        {
            var client = hub.Get(msg.Messenger);

            var (user, isNew) = await users.FindOrCreateAsync(msg, client, HomeRoomName, ct);
            if (user.IsBlocked) return;

            TrackVisit(user, isNew);

            // сообщение юзера тоже "сдвигает" notify-сообщения вверх
            notifyStore.OnChatMessage(user.Id);

            // рум, который нарисовал последний экран (его нижняя клавиатура сейчас у юзера) — для KeyboardMapFor
            var (prevRoom, prevStep) = (user.Room, user.RoomStep);

            var request = new BotRequest
            {
                Message = msg,
                RawText = msg.Text,
            };
            ResolveAction(user, msg, request);

            var session = new BotSession
            {
                User = user,
                Request = request,
                Client = client,
                Tariffs = tariffs,
                IsAdmin = settings.Admins.IsAdmin(msg.Messenger, msg.UserId),
                IsNewUser = isNew,
                CancellationToken = ct,
                Engine = this,
            };
            session.Response = new BotResponse(request);
            session.Subscription = await subscriptions.GetActiveAsync(user.Id, ct);

            ApplyGlobalActions(session);

            if (session.IsAdmin && request.Action == "/reply")
            {
                await HandleAdminReplyAsync(session);
            }

            BotResponse response;
            try
            {
                response = await RunRoomAsync(session);

                // сейвы, которые рум трогал — сохраняем только при успешном ответе
                await saves.FlushAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Error(ex, "[BotEngine] room error. User #{UserId} {Room}:{Step}", user.Id, user.Room, user.RoomStep);

                SetRoomState(user, HomeRoomName, 0, null);
                session.Notices.Clear();
                response = new BotResponse().Alert(
                    "❌ Кажется бот сломался :(\nМы вернули вас на главную.",
                    "🏠 На главную", BotActions.Home);
            }

            FinalizeResponse(session, response);

            user.LastKeyboardJson = await PrepareKeyboardAsync(user, response, prevRoom, prevStep, ct);
            user.LastActivityAt = DateTime.UtcNow;
            await users.UpdateAsync(user);

            await sender.SendAsync(user, response, ct);
        }

        /// <summary> Аналитика: новый игрок / был раньше и зашёл в новый день (LastActivityAt ещё от прошлого сообщения) </summary>
        private void TrackVisit(BotUserModel user, bool isNew)
        {
            if (isNew)
            {
                analytics.Increment(AnalyticsKeys.UserReg);
            }
            else if (user.LastActivityAt != null && DateOnly.FromDateTime(BotTime.ToLocal(user.LastActivityAt.Value)) < BotTime.LocalToday)
            {
                analytics.Increment(AnalyticsKeys.UserBackDay);
            }
        }

        /// <summary>
        /// Показать юзеру рум без входящего сообщения — например, оплата подтвердилась в фоне.
        /// Отправляется полноценный ответ рума, так что клавиатура у юзера тоже обновится.
        /// onlyIf — показать, только если юзер сейчас в нужном состоянии (иначе false и ничего не отправлено).
        /// </summary>
        public async Task<bool> PushRoomAsync(long botUserId, string? roomName, int step, string? notice,
            Func<BotUserModel, bool>? onlyIf = null, CancellationToken ct = default, string? dataJson = null)
        {
            var user = await users.GetCachedAsync(botUserId, ct);
            if (user == null || user.IsBlocked) return false;
            if (onlyIf != null && !onlyIf(user)) return false;

            var (prevRoom, prevStep) = (user.Room, user.RoomStep);
            var client = hub.Get(user.Messenger);
            var request = new BotRequest
            {
                Message = new BotIncomingMessage { Messenger = user.Messenger, ChatId = user.ChatId, UserId = user.ExternalId },
            };

            var session = new BotSession
            {
                User = user,
                Request = request,
                Client = client,
                Tariffs = tariffs,
                IsAdmin = settings.Admins.IsAdmin(user.Messenger, user.ExternalId),
                IsNewUser = false,
                CancellationToken = ct,
                Engine = this,
            };
            session.Response = new BotResponse(request);
            session.Subscription = await subscriptions.GetActiveAsync(user.Id, ct);

            BotResponse response;
            try
            {
                response = await RedirectAsync(session, roomName ?? HomeRoomName, step, dataJson, keepData: false, notice);
                await saves.FlushAsync();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Log.Error(ex, "[BotEngine] push room {Room} to user #{UserId} failed", roomName ?? HomeRoomName, user.Id);
                return false;
            }

            FinalizeResponse(session, response);

            user.LastKeyboardJson = await PrepareKeyboardAsync(user, response, prevRoom, prevStep, ct);
            await users.UpdateAsync(user);

            return await sender.SendAsync(user, response, ct);
        }

        /// <summary>
        /// ВК присылает action в payload. ТГ (reply клавиатура) присылает текст кнопки —
        /// ищем его в последней отправленной клавиатуре юзера.
        /// </summary>
        private static void ResolveAction(BotUserModel user, BotIncomingMessage msg, BotRequest request)
        {
            var text = (msg.Text ?? "").Trim();

            if (!string.IsNullOrEmpty(msg.Command))
            {
                // ВК: кнопка нижней клавиатуры, оставшейся от другого рума (сейчас на экране inline-сообщение) — вернём в тот рум
                if (msg.Messenger == EMessenger.Vk && !msg.IsInlineButton
                    && TryFindPinned(user.LastKeyboardJson, text, msg.Command, out var pinnedRoom, out var pinnedStep))
                {
                    SetRoomState(user, pinnedRoom, pinnedStep, null);
                }

                request.Action = msg.Command!;
                return;
            }

            if (text.StartsWith('/'))
            {
                // "/start@MyBot payload" -> "/start"
                request.Action = text.Split(' ', '@')[0].ToLowerInvariant();
                request.Text = text;
                return;
            }

            var map = BotResponse.ParseKeyboardMap(user.LastKeyboardJson);
            if (text.Length > 0 && map.TryGetValue(text, out var action))
            {
                // кнопка нижней клавиатуры, оставшейся от другого рума (сейчас на экране inline-сообщение) — вернём в тот рум
                if (TryUnpin(action, out var room, out var step, out var pinnedAction))
                {
                    SetRoomState(user, room, step, null);
                    action = pinnedAction;
                }

                request.Action = action;
                return;
            }

            request.Text = text;
        }

        private void ApplyGlobalActions(BotSession s)
        {
            var action = s.Request.Action;
            string? room = null;

            switch (action)
            {
                case "/start":
                case "/menu":
                case BotActions.Home:
                    room = HomeRoomName;
                    break;

                case "/subscription":
                case BotActions.Subscription:
                    room = nameof(SubscriptionRoom);
                    break;

                case BotActions.Buy:
                    room = nameof(TariffsRoom);
                    break;

                case "/account":
                case "/profile":
                case BotActions.Account:
                    room = nameof(AccountRoom);
                    break;

                case "/time":
                case BotActions.LocalTime:
                    room = nameof(LocalTimeRoom);
                    break;

                case "/timers":
                case BotActions.TimedActions:
                    room = nameof(TimedActionRoom);
                    break;

                case "/admin":
                case BotActions.Admin:
                    if (s.IsAdmin) room = nameof(AdminRoom);
                    break;
            }

            if (room != null)
            {
                SetRoomState(s.User, room, 0, null);
                s.Request.Action = "";
                s.Request.Text = "";
            }

            if (!rooms.Exists(s.User.Room))
            {
                SetRoomState(s.User, HomeRoomName, 0, null);
            }
        }

        internal async Task<BotResponse> RunRoomAsync(BotSession session)
        {
            var type = rooms.Get(session.User.Room) ?? options.HomeRoom!;

            var room = (BaseRoom)ActivatorUtilities.CreateInstance(serviceProvider, type);
            room.Session = session;

            await room.InitAsync();
            return await room.HandleAsync();
        }

        internal async Task<BotResponse> RedirectAsync(BotSession s, string roomName, int step, string? dataJson, bool keepData, string? notice)
        {
            s.Request.RedirectsCount++;
            if (s.Request.RedirectsCount > settings.MaxRedirects)
            {
                throw new InvalidOperationException($"Too many redirects. Last: {roomName}:{step}");
            }

            var sameRoom = s.User.Room == roomName;

            s.User.Room = roomName;
            s.User.RoomStep = step;

            if (dataJson != null) s.User.RoomDataJson = dataJson;
            else if (!keepData || !sameRoom) s.User.RoomDataJson = null;

            if (!string.IsNullOrWhiteSpace(notice)) s.Notices.Add(notice);

            // после перехода рум рисуется "с чистого листа"
            s.Request.Action = "";
            s.Request.Text = "";
            s.Response = new BotResponse(s.Request);

            return await RunRoomAsync(s);
        }

        /// <summary>
        /// Ответ админа в поддержку: /reply 15 текст ответа
        /// Юзер получит сообщение, у админа текущий рум перерисуется с уведомлением.
        /// </summary>
        private async Task HandleAdminReplyAsync(BotSession s)
        {
            var parts = s.Request.Text.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length < 3 || !long.TryParse(parts[1].TrimStart('#'), out var userId))
            {
                s.Notices.Add("Формат ответа: /reply <id юзера> <текст>");
            }
            else
            {
                var ok = await notifier.SendTextAsync(userId, "💬 Ответ поддержки:\n\n" + parts[2], s.CancellationToken);
                s.Notices.Add(ok ? $"✅ Ответ отправлен юзеру #{userId}" : $"❌ Не удалось отправить юзеру #{userId}");
            }

            s.Request.Action = "";
            s.Request.Text = "";
        }

        private const string MenuButtonText = "🏠 Меню";
        private const string MenuKeyboardText = "👇 Вернуться в меню — кнопка внизу";

        /// <summary>
        /// Карта клавиатуры для LastKeyboardJson. Если ответ уходит с inline-кнопками, нижняя клавиатура прошлого экрана больше
        /// не нужна — меняем её на одну кнопку "🏠 Меню". Inline и нижнюю клавиатуру в одном сообщении не отправить (ни ТГ, ни ВК),
        /// поэтому она уходит отдельным коротким сообщением перед экраном — один раз, пока внизу не появится другая.
        /// </summary>
        private async Task<string> PrepareKeyboardAsync(BotUserModel user, BotResponse response, string prevRoom, int prevStep, CancellationToken ct)
        {
            if (BotSender.UsesInlineKeyboard(user, response))
            {
                if (IsMenuKeyboard(user.LastKeyboardJson)) return user.LastKeyboardJson!;

                var menu = new BotResponse { Text = MenuKeyboardText };
                menu.AddButton(MenuButtonText, BotActions.Home);

                if (await sender.SendAsync(user, menu.ToOutgoing(), ct)) return menu.BuildKeyboardMapJson();
                // не отправилось — внизу осталась старая клавиатура, её кнопки привяжем к прошлому руму
            }

            return KeyboardMapFor(user, response, prevRoom, prevStep);
        }

        private static bool IsMenuKeyboard(string? keyboardJson)
        {
            var map = BotResponse.ParseKeyboardMap(keyboardJson);
            return map.Count == 1 && map.TryGetValue(MenuButtonText, out var action) && action == BotActions.Home;
        }

        private const string PinnedPrefix = "@@";

        /// <summary>
        /// Карта "текст кнопки -> action". Если ответ уходит inline-кнопками (notify), нижняя reply-клавиатура
        /// у юзера остаётся от прошлого экрана — её кнопки оставляем в карте, привязав к руму, который её нарисовал
        /// ("@@HomeRoom:0|stats"): нажмут — вернёмся в тот рум с этим action. Inline-нажатия приходят callback'ом, карта им не нужна.
        /// </summary>
        private static string KeyboardMapFor(BotUserModel user, BotResponse response, string prevRoom, int prevStep)
        {
            if (!BotSender.UsesInlineKeyboard(user, response)) return response.BuildKeyboardMapJson();

            var pinned = BotResponse.ParseKeyboardMap(user.LastKeyboardJson).ToDictionary(
                x => x.Key,
                x => x.Value.StartsWith(PinnedPrefix, StringComparison.Ordinal) ? x.Value : $"{PinnedPrefix}{prevRoom}:{prevStep}|{x.Value}");

            return System.Text.Json.JsonSerializer.Serialize(pinned);
        }

        /// <summary> ВК присылает action сам, по карте ищем только рум, который нарисовал кнопку: по тексту, а обрезанную до 40 символов — по action </summary>
        internal static bool TryFindPinned(string? keyboardJson, string text, string command, out string room, out int step)
        {
            var map = BotResponse.ParseKeyboardMap(keyboardJson);

            if (map.TryGetValue(text, out var value) && TryUnpin(value, out room, out step, out var action) && action == command) return true;

            foreach (var v in map.Values)
            {
                if (TryUnpin(v, out room, out step, out action) && action == command) return true;
            }

            room = ""; step = 0;
            return false;
        }

        private static bool TryUnpin(string value, out string room, out int step, out string action)
        {
            room = ""; step = 0; action = value;
            if (!value.StartsWith(PinnedPrefix, StringComparison.Ordinal)) return false;

            var bar = value.IndexOf('|');
            var colon = value.LastIndexOf(':', bar < 0 ? value.Length - 1 : bar);
            if (bar < 0 || colon < PinnedPrefix.Length || !int.TryParse(value[(colon + 1)..bar], out step)) return false;

            room = value[PinnedPrefix.Length..colon];
            action = value[(bar + 1)..];
            return room.Length > 0;
        }

        private static void SetRoomState(BotUserModel user, string room, int step, string? dataJson)
        {
            user.Room = room;
            user.RoomStep = step;
            user.RoomDataJson = dataJson;
        }

        private static void FinalizeResponse(BotSession s, BotResponse response)
        {
            if (s.Notices.Count > 0)
            {
                var notices = string.Join("\n\n", s.Notices);
                response.Text = string.IsNullOrWhiteSpace(response.Text) ? notices : notices + "\n\n" + response.Text;
            }

            if (string.IsNullOrWhiteSpace(response.Text)) response.Text = "…";

            // без кнопок юзер застрянет — всегда даём выход
            if (response.ButtonsCount == 0) response.AddButton("🏠 На главную", BotActions.Home);
        }
    }
}
