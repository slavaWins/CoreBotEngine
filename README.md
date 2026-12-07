# CoreBotEngine

Общий движок ботов: Telegram + VK (long polling), румы, юзеры, подписки, оплаты, админка.
Подключается в бота как git submodule в папку `CoreBotEngine`.

## Подключить в новый бот

    git submodule add <url-репо-движка> CoreBotEngine
    git submodule update --remote CoreBotEngine   # обновить движок

1. `ProjectReference` на `..\CoreBotEngine\CoreBotEngine.csproj`
2. Контекст бота наследуется от `BotEngineContextBase`
3. В `ProgramBuilder.AddServices()`:

```csharp
builder.Services.AddBotEngine<ApplicationContext>(builder.Configuration, o => o.HomeRoom = typeof(HomeRoom));
builder.Services.AddPaymentProvider<MyProvider>(); // при необходимости
builder.Services.AddBotSeed<MySeed>();             // при необходимости
```

4. Секция `Bot` в appsettings (см. GameBotService).

## Что внутри

| Папка | |
|---|---|
| `Messengers/` | клиенты и поллинг ТГ/ВК без сторонних пакетов |
| `Engine/` | `BaseRoom`, `BotEngine`, роутинг, отправка |
| `Rooms/` | общие румы: `SubscriptionRoom`, `TariffsRoom`, `TestPaymentRoom`, `AdminRoom`, `AccountRoom`, `LocalTimeRoom` |
| `Ai/` | `AiModelService` (LLM), `ContentModerationService` (модерация) |
| `Profile/` | `ProfileService`: публичное имя и логин игрока |
| `Commons/` | `BotTime`, `BotFormat` (числа, прогресс-бары, длительность) |
| `TimedActions/` | действия по таймеру: модель, сервис, воркер (`TimedActionRoom` — экран ожидания) |
| `Payments/` | тарифы, `IPaymentProvider`, `PaymentService`, `SubscriptionService` |
| `Data/` | модели `bot_*`, репозитории, сиды |
| `Admin/` | статистика для админки |
| `Analytics/` | счётчики событий по дням: `AnalyticsService`, отчёт для админки |

Рум движка можно переопределить: создай в боте класс с тем же именем (например `TariffsRoom`) — будет использован он.

## Юнит-тесты (`CoreBotEngine.Tests`)

xUnit, запуск — Test Explorer в Visual Studio или `dotnet test CoreBotEngineDev.sln`. Сеть, токены и Postgres не нужны:
вместо HTTP и мессенджеров — `Fakes/`, тесты с БД (`Db/`) идут на EF InMemory. Боту проект не нужен, в его решение не добавлять.

## Форматирование (`Commons/BotFormat`)

```csharp
BotFormat.Number(151);          // "151"
BotFormat.Number(1525);         // "1.52к"
BotFormat.Number(2_000_000);    // "2кк"
Save.Coins.ToShortNumber();     // то же экстеншеном (int, long, double, decimal)
BotFormat.Number(1525, 1, "k"); // "1.5k" — знаков после точки и буква тысячи

BotFormat.ProgressBar(3, 6, 6, "⭐", "☆");  // "⭐⭐⭐☆☆☆"
BotFormat.ProgressBar(hp, maxHp, 10);       // 🟩🟩🟩⬜... (по умолчанию 🟩/⬜)
BotFormat.Percent(1, 3);                    // "33%"
BotFormat.Duration(TimeSpan.FromSeconds(65)); // "1 мин 5 с" (7 с, 2 ч 5 мин, 3 д 4 ч)
```

Дробная часть обрезается, а не округляется: 999 999 -> `999.99к`, полный прогресс-бар — только при 100%.

## Notify-сообщения (правка последнего сообщения)

Сообщение-статус, которое бот потом **редактирует**, а не шлёт заново (прогресс, "оплата проверяется" и т.п.). ТГ и ВК.

- `await NotifyAsync("текст")` в руме / `BotNotifier.NotifyAsync(userId, "текст")` в фоне — правит последнее
  notify-сообщение юзера; если его нет, оно давнее или не редактируется — отправляет новое. Клавиатуру не трогает.
- `Response.AsNotify(slot)` — ответ рума (с клавиатурой) уходит новым сообщением и запоминается как notify.
- Слоты (`NotifySlots.Main` по умолчанию): в каждом слоте помнится своё сообщение. Экраны настроек/оплаты
  обычные — их notify не затирает.
- "Давнее" — `Bot:Notify`: старше `EditMaxAgeMinutes` или после него в чате больше `EditMaxMessagesAfter` сообщений.
- Хранится в памяти и в таблице `bot_notify_messages`: после рестарта запись поднимается из БД, и таймеры
  продолжают править то же сообщение (сообщения в чате до рестарта в `EditMaxMessagesAfter` не считаются). ТГ правит до 48 ч,
  ВК — до 24 ч (старше 48 ч записи удаляются). Новое поле движка — в боте нужна миграция.
- **ТГ:** сообщение с нижней (reply) клавиатурой ТГ редактировать не даёт ("message can't be edited"), поэтому ответ рума
  с `AsNotify` уходит с **inline-кнопками** под сообщением (нажатие — callback с action), при правке кнопки
  передаются заново. Нижняя клавиатура меняется на одну кнопку «🏠 Меню» (короткое сообщение при входе на экран). action длиннее 64 байт —
  inline нельзя, уйдёт обычная клавиатура (в лог предупреждение). ВК — так же: лимит 10 кнопок,
  нажатие — событие `message_event` (включить «Действие с сообщением» в Long Poll API; выключено — кнопка шлёт сообщение от юзера).
- **ТГ:** сообщение с нижней (reply) клавиатурой ТГ редактировать не даёт ("message can't be edited"), поэтому ответ рума
  с `AsNotify` уходит с **inline-кнопками** под сообщением (нажатие — callback с action), при правке кнопки
  передаются заново. Нижняя клавиатура меняется на одну кнопку «🏠 Меню» (короткое сообщение при входе на экран). action длиннее 64 байт —
  inline нельзя, уйдёт обычная клавиатура (в лог предупреждение). ВК — так же: лимит 10 кнопок,
  нажатие — событие `message_event` (включить «Действие с сообщением» в Long Poll API; выключено — кнопка шлёт сообщение от юзера).
- `BotSender.TryEditNotifyAsync` / `BotNotifier.TryEditNotifyAsync` — **только правка**, новое сообщение не шлётся
  (для таймеров, которые обновляются сами раз в N минут). `EditMaxAgeMinutes` не учитывается, лимит — 23 ч и
  `EditMaxMessagesAfter`. Не получилось — `false`, слот забывается до следующего экрана рума.
- Транспорт: `IMessengerClient.SendAsync` возвращает id сообщения, `EditTextAsync(chatId, messageId, text)`.
- Подробно, с примерами и «чего не делать» — скилл `.claude/skills/bot-notify`.

## Действия по таймеру (`TimedActions`)

Открыть ящик, отремонтировать машину и т.п.: идёт N секунд, прогресс виден, в конце — переход в рум с контекстом.

```csharp
if (AddButton("📦 Открыть ящик", "open").Is)
    return await StartTimedAction(new TimedActionRequest
    {
        Key = "chest.open",                       // одно открытое действие с таким ключом на юзера
        Title = "📦 Вы открываете ящик…",
        Duration = TimeSpan.FromSeconds(7),
        Data = new ChestOpenResult { Coins = 120 }, // любой класс — придёт в рум результата
        // ForceTransition = true — перевести в конце, даже если юзер ушёл в другой рум
    }.ResultIn<ChestRewardRoom>());

// в ChestRewardRoom:
var reward = GetData<ChestOpenResult>();
```

- Юзер попадает на экран ожидания `TimedActionRoom`: прогресс-бар, сколько осталось, "🔄 Обновить", "🏠 На главную".
  Экран — notify-сообщение действия, `TimedActionWorker` его правит: не чаще `MinUpdateIntervalSeconds` (3 с) и не больше
  `MaxAutoUpdates` (6) раз за действие. Интервал = max(3 с, длительность / 7).
- Ушёл в настройки/оплату — правится сообщение прогресса, а не их экраны (сообщение уехало далеко — придёт новое).
- Время вышло: юзер на экране ожидания (или `ForceTransition`) — переход в `ResultRoom` с `Data`. Иначе действие
  `Ready`, в сообщении "✅ Готово" + `/timers`. Забрать — `/timers`, кнопка `AddTimedActionsButtonAsync()` (на главной) или `OpenTimedAction(action)`.
- `GetTimedActionAsync(key)` — идёт ли уже такое действие. Ресурсы списывать до `StartTimedAction`, награду
  начислять в руме результата с флагом в контексте (как `Claimed` в `ChestOpenResult`), чтобы не начислить дважды.
- Таблица `bot_timed_actions` (переживает рестарт). Настройки — `Bot:TimedActions`. Пример — `GameBotService/Domain/Rooms/ChestRoom.cs`.

## Уровни подписки (`ESubscriptionPlan`)

`None` < `Plan1` < `Plan2` < `Plan3` (выше не будет). Уровень тарифа — поле `Plan` в `Bot:Tariffs`
(не задан — по порядку тарифов, с предупреждением в логе). Несколько тарифов могут иметь один уровень (месяц/год).

```csharp
if (AddButton(HasPlan(ESubscriptionPlan.Plan1) ? "🔮 Оракул" : "🔮 Оракул 🔒", "oracle").Is) ...
if (!HasPlan(ESubscriptionPlan.Plan2)) return await Paywall(ESubscriptionPlan.Plan2); // "🔒 Доступно с тарифа VIP"
var title = PlanTitle(ESubscriptionPlan.Plan2);                                     // "VIP"
```

В руме: `Plan`, `HasPlan(min)` (уровень не ниже), `IsPaid` (= `Plan > None`), `Paywall(plan, text?)`, `PlanTitle(plan)`.
В боте удобно завести алиасы: `Plans.Pro = ESubscriptionPlan.Plan1` (см. `GameBotService/Domain/Plans.cs`).

## Напоминание о боте (`BotReminderWorker`)

Юзер не заходил `Bot:Reminder:InactiveMinutes` (по умолчанию 5760 = 4 дня) — одно сообщение `Text`. Один раз за период
неактивности (`bot_users.ReminderSentAt`): зашёл и снова пропал — напомнит снова. Заблокированным не шлёт.

```json
"Reminder": { "Enabled": true, "InactiveMinutes": 5760, "Text": "👋 Давно не виделись! Загляни в бота: /start", "CheckIntervalSeconds": 300 }
```

Запретить напоминание отдельным юзерам (выключил уведомления и т.п.) — `IBotReminderFilter` в боте:
`builder.Services.AddReminderFilter<MyFilter>()`. Новое поле `ReminderSentAt` — в боте нужна миграция.

## Аналитика (`Analytics/`)

Счётчики событий по дням. В БД одна строка на ключ и день (`bot_analytics`), переписка и отдельные события не хранятся.

```csharp
public class MyRoom(AnalyticsService analytics) : BaseRoom   // в любой рум, сервис или воркер

analytics.Increment("chest.open");                           // +1 за сегодня (день — по Bot:UtcOffsetHours)
analytics.Increment("coins.spent", 150);

var rows = await analytics.GetAsync("chest.open", days: 30);             // по дням: row.Day, row.Value
var may = await analytics.GetAsync("chest.open", new DateOnly(2026, 5, 1), new DateOnly(2026, 5, 31));
```

`Increment` в БД не ходит: копит в памяти, `AnalyticsWorker` сохраняет раз в 10 секунд и при остановке бота.
Упал процесс — теряется не больше последних 10 секунд.

Отчёт — «🛠 Админка» → «📈 Аналитика» (7 / 30 / 60 дней). Онлайн считается по `bot_users.LastActivityAt`. Название метрики:
`o.AnalyticsMetrics.Add(new("chest.open", "Открыли ящик"))` в `AddBotEngine`. Без названия ключ появится в отчёте сам, когда будут данные.

Движок пишет: `user.reg` (новый игрок), `user.back.day` (был раньше и зашёл в новый день, раз в день на игрока),
`vk.longpoll.restart`. Воронка в админке — отдельно, по `bot_events` (`TrackAsync`, один раз на юзера).

## Сообщение админу о запуске (`AdminStartupNotifier`)

После старта бот пишет админам из `Bot:Admins` «✅ Бот «APP_NAME» запущен» и время. Сначала в ТГ, в ВК — только если в ТГ
никому не доставлено. Админ должен хоть раз написать боту. Выключить — `Bot:Admins:NotifyOnStart = false`.

## Локальное время игрока (`LocalTimeRoom`)

Экран «🕐 Который у вас сейчас час?»: кнопки с текущим часом в каждом поясе (12, 13, 14…, без слов «часовой пояс»),
можно написать час сообщением («14», «14 ч»), не похожее на час не принимается. Результат — `bot_users.UtcOffsetMinutes` (null — время бота).
Открыть: `return await OpenLocalTime();` (вернёт обратно), `/time`, кнопка «🕐 Часовой пояс» в «⚙️ Аккаунт».
В румах: `HasLocalTime`, `UserNow`, `UserToday`, `FormatUserTime(utc)`; вне румов — `BotTime.LocalNowFor(user.UtcOffsetMinutes)`.
Настройки — `Bot:LocalTime`. Подробно — скилл `.claude/skills/bot-local-time`.

## Кэш игрока (`Engine/BotPlayerCache`)

Короткий кэш в памяти: строка `bot_users`, активная подписка, JSON сейва. Пока юзер жмёт кнопки, они не грузятся
из БД на каждое сообщение. `Bot:Cache`: `PlayerSeconds` (120, продлевается при обращении), `MaxSeconds` (600 с загрузки).

- **Сам обновляется** при любом `SaveChanges` через EF (хук в `BotEngineContextBase`): у юзера переносятся изменённые
  поля, подписка сбрасывается, сейв кладётся новый. Репозитории, `ProfileService`, сейвы, оплаты — ничего делать не надо.
- **Мимо EF** (SQL, `ExecuteUpdate`, Directus, другой сервис) — сбросить руками:
  в руме `CleanPlayerCache()` / `CleanPlayerCache(userId)`, в воркерах и контроллерах — инжект `BotPlayerCache`,
  `Clean(userId)`, `CleanSubscription(userId)`, `CleanAll()`.
- Подписку в текущем запросе перечитать — `await ReloadSubscriptionAsync()` (идёт мимо кэша).
- Юзер через кэш: `BotUserRepository.GetCachedAsync(id)` / `FindCachedAsync(messenger, externalId)` — объект
  прицеплен к контексту, `UpdateAsync` работает как обычно. Кэш отдаёт копии.
- Кэш на один процесс. Несколько экземпляров бота на одну базу — `Bot__Cache__Enabled=false`.

## AI: две модели

`Bot:Ai:Model` — основная (`MakeRaw`, `MakeWithFormat`), `Bot:Ai:FastModel` — дешёвая и быстрая для проверок
(`MakeFastRaw`, `MakeFastWithFormat`). `FastReasoningEffort` (`minimal` для gpt-5*) — пусто для моделей без reasoning.

## Модерация (`ContentModerationService`)

Имена, логины и любой текст, который увидят другие игроки. Сначала локальный стоп-лист (мат, в том числе
замаскированный латиницей/цифрами/точками; служебные имена; ссылки) — бесплатно и мгновенно, потом `FastModel`
(мат, оскорбления, расизм, политика, экстремизм, 18+, наркотики, реклама).

```csharp
var m = await moderation.CheckAsync(text, EModerationKind.Text, Ct); // PublicName / Login / Text
if (!m.IsAllowed) return await Refresh(m.UserMessage);

if (!await moderation.IsAllowedAsync(clanName)) ...                  // когда причина не нужна
```

`m.IsChecked = false` — AI не ответил; тогда `IsAllowed` = `Bot:Moderation:AllowWhenAiFails` (по умолчанию `false`).
Свои стоп-слова — `Bot:Moderation:ExtraBannedWords`.

## Профиль игрока (`ProfileService`, `AccountRoom`)

`BotUserModel.PublicName` — публичное имя (`DisplayName` берёт его первым), `Login` — уникальный логин (латиница).
Кнопка "⚙️ Аккаунт" в `AddCoreMenuButtons()`, команды `/account`, `/profile`.

```json
"Profile": {
  "PublicNameChangeEnabled": true, "PublicNameChangesPerDay": 1,
  "LoginChangeEnabled": false,     "LoginChangesPerDay": 1
}
```

Лимит — по локальным суткам бота. Неудачная попытка (формат, модерация, занятый логин) лимит не тратит.
Из своего кода: `await profile.ChangePublicNameAsync(User, newName, Ct)` — вернёт `IsSuccess` и готовый `Message`.

Новые поля в `bot_users` — в боте нужна миграция (в GameBotService уже есть `bot_user_profile`).

## Оплата через Т-Банк (`Payments/Tinkoff`)

Интернет-эквайринг Т-Банка (API v2). Юзер получает ссылку на платёжную форму банка (карта, СБП).

```json
"Payments": {
  "Tinkoff": {
    "Enabled": true,
    "Mode": "demo",                       // demo — DEMO-терминал, prod — боевой
    "Demo": { "TerminalKey": "...DEMO", "Password": "..." },
    "Prod": { "TerminalKey": "", "Password": "" },
    "CheckIntervalSeconds": 15,           // как часто спрашивать статус у банка
    "PaymentLifetimeMinutes": 15,         // сколько живёт ссылка на оплату
    "ReturnUrl": "https://site.ru/paid"   // куда форма отправит юзера после оплаты (SuccessUrl/FailUrl — отдельно)
  }
}
```

**Вебхуки не нужны.** Бот может быть полностью закрыт снаружи: `PaymentPollingWorker` сам опрашивает банк
(`GetState`) по неоплаченным платежам, при `CONFIRMED` выдаёт подписку и пишет юзеру "✅ Оплата получена".
Если юзер в этот момент на экране оплаты — бот переводит его на главную, и клавиатура меняется; ссылка истекла —
возвращает к тарифам. Опрашиваются только Pending-платежи и только пока жива ссылка (+10 минут на финальный статус),
отменённые юзером больше не проверяются. Кнопка "🔄 Проверить оплату" делает то же самое сразу. Двухстадийный терминал (`AUTHORIZED`) подтверждается
автоматически (`Confirm`). "Отменить" сначала проверяет статус (успел оплатить — подписка выдаётся, денег не возвращаем), потом отменяет
платёж в банке, чтобы старая ссылка не сработала. Если банк не ответил — платёж досматривается до конца жизни ссылки.

**Сертификаты.** `securepay.tinkoff.ru` работает на сертификате Минцифры (Russian Trusted CA), которого нет
в хранилищах Windows/Linux. Они лежат в `Certs/Tinkoff`, при сборке копируются в `{папка бота}/Certs/Tinkoff`
и используются только для запросов к банку (в систему ничего не ставится). Другая папка — `Tinkoff:CertsDir`.

## VK Донат (`Payments/VkDonut`)

Только для юзеров ВК. Ключей и вебхуков нет: события приходят в тот же Long Poll, что и сообщения.

```json
"VkDonut": {
  "Enabled": true,
  "Regular": { "Enabled": true, "Url": "" },        // пусто — https://vk.com/donut/club{id}
  "OneTime": { "Enabled": true, "PostUrl": "https://vk.com/wall-1_2", "EventTypes": [] }
}
```

В сообществе: Монетизация → VK Донат → «Регулярная поддержка» и «Разовые донаты»;
Управление → Работа с API → Long Poll API → Типы событий → все события VK Донат.

- **Регулярная поддержка** (`vk_donut`): `donut_subscription_create` / `prolonged` — выдать / продлить подписку,
  `cancelled` / `expired` — не продлевать (доступ до конца срока), `price_changed` (`amount_new` > 0) — включить подписку,
  если её нет или она отменена (ВК шлёт его и при возврате после отмены; оплаченный срок не меняется).
  **Любая сумма даёт максимальный месячный тариф** (`VkDonutRegularProvider.TopTariff`, 28–31 день): уровни не различаем.
  Цена в VK Донат должна быть как у этого тарифа; для остальных тарифов способ оплаты не показывается.
- Отменить подписку из бота нельзя (нет API) — «💳 Подписка» показывает, где это сделать в ВК (`ManualCancelText`).
- Работаем только по событиям. Срок вышел, а `prolonged` не пришло — ждём ещё день (`RenewalGrace`), потом закрываем.
  Событие, пришедшее при выключенном боте, теряется.
- **Разовый донат** (`vk_donut_once`): в документации ВК нет события о нём. Способ оплаты скрыт, пока в `EventTypes`
  не указан тип события. Узнать его: ВК → «🛠 Админка» → «🧪 VK Донат» (`VkDonutTestRoom`) — отправить донат и посмотреть, что пришло.

## Выбор способа оплаты

Доступен один способ оплаты — шаг «Выберите способ оплаты» пропускается, после выбора тарифа сразу открывается оплата.

Свою платёжку без вебхуков можно сделать так же: реализовать `IPollingPaymentProvider` — воркер подхватит её сам.

