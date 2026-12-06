---
name: bot-local-time
description: Использовать, когда боту нужно локальное время игрока — спросить "сколько у вас сейчас времени", показать время/дату по его часам, дневные лимиты и награды по его суткам, напоминания и рассылки в его утро/вечер. Как подключить LocalTimeRoom движка и чем считать время.
---

# Локальное время игрока (`LocalTimeRoom`, `BotTime`)

Игроку не показываем «часовые пояса» — их никто не знает. Экран спрашивает **«🕐 Который у вас сейчас час?»**,
кнопки — текущий час в каждом поясе (`12`, `13`, `14`…; минуты не показываем — смущают). Можно написать час сообщением
(`14`, `14 ч`, `14 часов`; `14:05` тоже примем) — не похожее на час (`абв`, `25`) не принимается, игрок видит `WrongInput`.
Первый экран — пояса России (GMT+2…+12), «🌍 Другое время» — остальной мир (там на кнопке час + пояс: `14 (GMT+5:30)`).

Результат: `bot_users.UtcOffsetMinutes` (`int?`, минуты от UTC, 420 = GMT+7). `null` — игрок не указывал,
везде берётся время бота `Bot:UtcOffsetHours`. В БД время по-прежнему только UTC.

## Подключить в боте

1. Поле `UtcOffsetMinutes` уже в модели движка. Если в боте ещё нет миграции с ним — дать пользователю команду
   (руками миграции не писать, см. скилл `ef-migrations` бота):
   ```
   Add-Migration bot_user_utc_offset -Project GameBotService -StartupProject GameBotService
   ```
2. Ничего регистрировать не нужно: рум и настройки подключаются в `AddBotEngine`.
   Уже работают: кнопка «🕐 Часовой пояс» в «⚙️ Аккаунт» и команда `/time`.
3. При желании — секция `Bot:LocalTime` в `appsettings.json` (и в `.env.example`):
   ```json
   "LocalTime": { "MainOffsetsHours": [ 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12 ], "ButtonsInRow": 4, "ShowInAccount": true }
   ```
   `MainOffsetsHours` — пояса первого экрана (часы от UTC; пусто — России), `ShowInAccount=false` — убрать кнопку из аккаунта.

## Открыть экран из своего рума

```csharp
// после выбора (или "Назад") игрок вернётся в этот же рум, шаг и контекст, сверху — "✅ Запомнил: у вас сейчас 14:25 (GMT+7)"
if (AddButton("🕐 Часовой пояс", "time").Is) return await OpenLocalTime();

// спросить один раз, пока не указал
if (!HasLocalTime && AddButton("🕐 Указать время", "time").Is) return await OpenLocalTime();
```

Глобальная кнопка из любого места — `AddButton("🕐 Время", BotActions.LocalTime)` (вернёт на главную).
Пример — `GameBotService/Domain/Rooms/HomeRoom.cs` (приветствие по часам игрока + кнопка, пока время не задано).

## Время в румах (`BaseRoom`)

| | |
|---|---|
| `HasLocalTime` | игрок указал своё время |
| `UserNow` | сейчас на его часах (`DateTime`) |
| `UserToday` | его сегодняшняя дата — **для дневных лимитов/наград** (`Save.Day != UserToday`) |
| `UserOffsetMinutes` | его сдвиг (или бота по умолчанию) |
| `FormatUserTime(utc)` / `FormatUserDateTime(utc)` | время из БД по его часам: `14:05` / `06.12.2026 14:05` |

`FormatDate` / `FormatDateTime` / `BotTime.LocalToday` — это время **бота**, не игрока. Для того, что игрок видит
«у себя», брать `User*`-версии. Пример — `DiceRoom`: броски сбрасываются в полночь игрока (`UserToday`).

## Вне румов (воркеры, рассылки, напоминания)

```csharp
var now = BotTime.LocalNowFor(user.UtcOffsetMinutes);           // сейчас у игрока
var today = BotTime.LocalTodayFor(user.UtcOffsetMinutes);       // его дата
var dayStartUtc = BotTime.LocalDayStartUtcFor(user.UtcOffsetMinutes); // начало его суток в UTC — для выборок из БД
var local = BotTime.ToLocal(utc, user.UtcOffsetMinutes);
BotTime.FormatOffset(330);                                      // "GMT+5:30"
BotTime.ParseHour("14 ч");                                       // 14, не час — null
BotTime.OffsetFromLocalHour("14");                              // сдвиг по часу на часах игрока или null
BotTime.OffsetFromLocalTime("14:05");                           // сдвиг по времени с минутами (пояса с 15/30/45 мин)
```

Напоминание «в 9 утра по часам игрока»: раз в минуту/пять выбирать юзеров, у которых `LocalNowFor(offset)` перешёл 9:00,
и помечать в сейве, что сегодня (`LocalTodayFor`) уже отправлено.

## Поменять тексты/поведение

- Рум движка переопределяется классом с тем же именем в боте (`LocalTimeRoom`).
- Или наследник с тем же именем: тексты — `protected virtual` `Question`, `Hint`, `OtherHint`, `WrongInput`,
  `SavedNotice(offset)`, `CurrentNotice(offset)` (пример — `UnSmokeBot/GameBotService/Domain/Rooms/LocalTimeRoom.cs`, на «ты»); `OnSavedAsync(offsetMinutes)` —
  хук после выбора (пересчитать расписание напоминаний и т.п.).
- action кнопок времени — `LocalTimeRoom.OffsetActionPrefix + минуты` (`core.tz:420`).
