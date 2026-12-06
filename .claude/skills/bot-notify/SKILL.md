---
name: bot-notify
description: Использовать, когда бот должен показать статус, который потом меняется (прогресс, таймер, "⏳ проверяю оплату…" → "✅ оплачено", "AI думает…"), или написать юзеру из фона (воркер, оплата, напоминание) так, чтобы не плодить сообщения в чате. NotifyAsync в руме, BotNotifier.NotifyAsync / TryEditNotifyAsync вне румов, Response.AsNotify, слоты.
---

# Notify-сообщения: правим одно сообщение, а не шлём новые

Notify-сообщение — это статус, который бот **редактирует** (ТГ `EditMessageText`, ВК `messages.edit`). Вместо
«⏳ 10%», «⏳ 50%», «✅ Готово» тремя сообщениями — одно сообщение, которое меняется. Работает в ТГ и ВК.

## Какой метод брать

| Задача | Метод |
|---|---|
| Статус из рума («⏳ Думаю…», потом результат) | `await NotifyAsync("текст")` |
| Сообщение из фона: воркер, оплата, напоминание | `BotNotifier.NotifyAsync(userId, "текст")` |
| Таймер, который сам обновляется раз в N минут — **без спама** | `BotNotifier.TryEditNotifyAsync(userId, "текст", slot)` |
| Экран рума (с кнопками), который потом будут править | `return Response.AsNotify(slot);` |
| Разовое сообщение, которое править не нужно («⏳ Думаю…» перед AI) | `await SendNowAsync("текст")` — не notify |
| Перевести юзера в рум и прислать его экран с клавиатурой | `BotNotifier.PushRoomAsync(userId, room, step, notice)` |

`NotifyAsync` и `TryEditNotifyAsync` **клавиатуру не трогают** — кнопки у юзера остаются от последнего экрана рума.

## NotifyAsync — правка или новое

Правит последнее notify-сообщение юзера в слоте. Отправляет **новое**, если:
- notify-сообщения в слоте ещё не было (рестарт не мешает — запись хранится и в БД, `bot_notify_messages`);
- оно давнее: старше `Bot:Notify:EditMaxAgeMinutes` (30) **или** после него в чате больше
  `Bot:Notify:EditMaxMessagesAfter` (6) сообщений — уехало вверх, правку никто не увидит;
- мессенджер отказался править (ТГ — старше 48 ч, ВК — 24 ч).

```csharp
// в руме: прогресс долгой операции
await NotifyAsync("⏳ Генерирую картинку… 0%");
// ...
await NotifyAsync("⏳ Генерирую картинку… 60%");
// ...
await NotifyAsync("✅ Картинка готова");
```

```csharp
// из фона (воркер, оплата): BotNotifier — singleton, инжектится куда угодно
public class MyWorker(BotNotifier notifier) : BackgroundService
{
    ...
    await notifier.NotifyAsync(userId, "✅ Оплата прошла, подписка до 06.01.2027", ct: ct);
}
```

Есть и `BotSender.NotifyAsync(user, text, slot, ct)` — если `BotUserModel` уже на руках в scope.

## TryEditNotifyAsync — только правка, без новых сообщений

Для того, что обновляется само по таймеру (обратный отсчёт, «до следующей сигареты 25 мин»). Если сообщение
уехало вверх (`EditMaxMessagesAfter`), старше 23 ч или не редактируется — вернёт `false` и **ничего не пришлёт**,
слот забудется. Возраст `EditMaxAgeMinutes` не учитывается. Сообщение в слоте появляется снова, когда рум
пришлёт экран с `Response.AsNotify(slot)` (юзер открыл экран, нажал «🔄 Обновить»).

```csharp
// рум: экран таймера сам становится notify-сообщением в своём слоте
SetText($"⏳ До следующей: {BotFormat.Duration(left)}");
if (AddButton("🔄 Обновить", "refresh").Is) return await Refresh();
return Response.AsNotify("smoke.timer");

// воркер: раз в N минут тихо правим этот экран
await notifier.TryEditNotifyAsync(userId, $"⏳ До следующей: {BotFormat.Duration(left)}", "smoke.timer", ct);
```

Текст правки должен включать всё, что было в сообщении (правка заменяет текст целиком). Кнопки при правке остаются.

## Слоты

У юзера в каждом слоте помнится своё последнее notify-сообщение. По умолчанию `NotifySlots.Main`.
Разные независимые статусы — разные слоты, иначе один затрёт другой:

```csharp
await NotifyAsync("⏳ Проверяю оплату…", "payment");
await notifier.NotifyAsync(userId, "✅ Оплачено", "payment");
```

- Имена слотов — константы в своём коде (`"payment"`, `"smoke.timer"`), не строки по месту.
- `NotifySlots.TimedAction(actionId)` — слот действия по таймеру (`TimedActions`, правит движок сам).
- Обычные экраны рума (настройки, оплата) — не notify, их правки notify не затирают.

## Чего не делать

- Не слать `SendNowAsync` / `SendTextAsync` в цикле для прогресса — для этого notify.
- Не звать `NotifyAsync` из воркера чаще, чем нужно юзеру: ТГ/ВК ограничивают частоту правок.
  Прогресс — не чаще раза в несколько секунд (как в `TimedActionWorker`: `Bot:TimedActions:MinUpdateIntervalSeconds`).
- Рестарт: notify-сообщения хранятся в `bot_notify_messages`, правка продолжается. Но расписание своих правок
  (когда воркеру снова править таймер) храни в своей таблице и подхватывай при старте воркера
  (пример — `SmokePlanRepository.ResumeTimersAsync` в UnSmokeBot). В каждом боте нужна миграция с этой таблицей.
- Числа в тексте — через `ToShortNumber()` / `BotFormat` (скилл `bot-number-format`).

## Настройки

`Bot:Notify` в `appsettings.json` (и `Bot__Notify__...` в `.env`):
`EditMaxAgeMinutes` (30) — старше не правим, а шлём новое; `EditMaxMessagesAfter` (6) — сколько сообщений в чате
может быть после notify, чтобы его ещё править.

Код: `Engine/BotNotify.cs` (слоты, хранилище), `Engine/BotDelivery.cs` (`BotSender`, `BotNotifier`),
`BotResponse.AsNotify`. Описание — README движка, раздел «Notify-сообщения».
