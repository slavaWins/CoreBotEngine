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
| `Rooms/` | общие румы: `SubscriptionRoom`, `TariffsRoom`, `TestPaymentRoom`, `AdminRoom` |
| `Payments/` | тарифы, `IPaymentProvider`, `PaymentService`, `SubscriptionService` |
| `Data/` | модели `bot_*`, репозитории, сиды |
| `Admin/` | статистика для админки |

Рум движка можно переопределить: создай в боте класс с тем же именем (например `TariffsRoom`) — будет использован он.
