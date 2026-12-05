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
| `Rooms/` | общие румы: `SubscriptionRoom`, `TariffsRoom`, `TestPaymentRoom`, `AdminRoom`, `AccountRoom` |
| `Ai/` | `AiModelService` (LLM), `ContentModerationService` (модерация) |
| `Profile/` | `ProfileService`: публичное имя и логин игрока |
| `Commons/` | `BotTime`, `BotFormat` (числа, прогресс-бары) |
| `Payments/` | тарифы, `IPaymentProvider`, `PaymentService`, `SubscriptionService` |
| `Data/` | модели `bot_*`, репозитории, сиды |
| `Admin/` | статистика для админки |

Рум движка можно переопределить: создай в боте класс с тем же именем (например `TariffsRoom`) — будет использован он.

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
```

Дробная часть обрезается, а не округляется: 999 999 -> `999.99к`, полный прогресс-бар — только при 100%.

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

Свою платёжку без вебхуков можно сделать так же: реализовать `IPollingPaymentProvider` — воркер подхватит её сам.

