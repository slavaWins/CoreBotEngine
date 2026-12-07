using CoreBotEngine.Commons;
using CoreBotEngine.Configs;
using CoreBotEngine.Engine;
using CoreBotEngine.Profile;

namespace CoreBotEngine.Rooms
{
    public enum AccountSteps
    {
        main = 0,
        publicName = 1,
        login = 2,
    }

    /// <summary>
    /// "⚙️ Аккаунт": публичное имя и логин игрока. Открывается кнопкой из AddCoreMenuButtons или /account.
    /// Что можно менять и сколько раз в сутки — Bot:Profile в appsettings.
    /// </summary>
    public class AccountRoom(ProfileService profile, LocalTimeSettings localTime) : BaseRoomEnum<AccountSteps>
    {
        public override async Task<BotResponse> HandleAsync()
        {
            return CurrentStep switch
            {
                AccountSteps.publicName => await PublicName(),
                AccountSteps.login => await Login(),
                _ => await Main(),
            };
        }

        private async Task<BotResponse> Main()
        {
            var s = profile.Settings;

            var text = "⚙️ Аккаунт\n\n"
                + $"👤 Имя: {User.DisplayName}";

            if (profile.CanChangeLogin || !string.IsNullOrEmpty(User.Login))
            {
                text += "\n🔑 Логин: " + (string.IsNullOrEmpty(User.Login) ? "не задан" : "@" + User.Login);
            }

            if (localTime.ShowInAccount)
            {
                text += HasLocalTime
                    ? $"\n🕐 Часовой пояс: {BotTime.FormatOffset(UserOffsetMinutes)} (сейчас {BotTime.FormatTime(UserNow)})"
                    : "\n🕐 Часовой пояс: не указан";
            }

            if (profile.CanChangePublicName)
            {
                text += $"\n\nСмен имени сегодня: осталось {profile.PublicNameChangesLeft(User)} из {s.PublicNameChangesPerDay}";
            }

            SetText(text);

            if (profile.CanChangePublicName && AddButton("✏️ Сменить имя", "name").Is)
            {
                return profile.PublicNameChangesLeft(User) > 0
                    ? await SetStep(AccountSteps.publicName)
                    : await Refresh($"⏳ Имя можно менять {s.PublicNameChangesPerDay} р. в сутки — на сегодня всё.");
            }

            if (profile.CanChangeLogin && AddButton(string.IsNullOrEmpty(User.Login) ? "🔑 Задать логин" : "🔑 Сменить логин", "login").Is)
            {
                return profile.LoginChangesLeft(User) > 0
                    ? await SetStep(AccountSteps.login)
                    : await Refresh($"⏳ Логин можно менять {s.LoginChangesPerDay} р. в сутки — на сегодня всё.");
            }

            if (localTime.ShowInAccount && AddButton("🕐 Часовой пояс", "time").Is) return await OpenLocalTime();

            AddLine();
            if (AddButton("🏠 На главную", BotActions.Home).Is) return await GoHome();

            return Response;
        }

        private async Task<BotResponse> PublicName()
        {
            var s = profile.Settings;

            if (!string.IsNullOrWhiteSpace(Text))
            {
                // Формат и лимит проверяем сразу, без AI
                var error = profile.ValidatePublicName(User, Text, out var name);
                if (error != null) return await Refresh("❌ " + error);

                await SendNowAsync($"⏳ Проверяю имя «{name}»…");

                var r = await profile.ChangePublicNameAsync(User, name, Ct);
                return r.IsSuccess
                    ? await SetStep(AccountSteps.main, r.Message)
                    : await Refresh(r.Message);
            }

            SetText("✏️ Новое имя\n\n"
                + "Напишите имя сообщением. Его будут видеть другие игроки.\n\n"
                + $"• от {s.PublicNameMinLength} до {s.PublicNameMaxLength} символов\n"
                + "• буквы, цифры, пробел, точка, дефис, _\n"
                + "• без мата, оскорблений и политики\n\n"
                + $"Осталось смен сегодня: {profile.PublicNameChangesLeft(User)}");

            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(AccountSteps.main);

            return Response;
        }

        private async Task<BotResponse> Login()
        {
            var s = profile.Settings;

            if (!string.IsNullOrWhiteSpace(Text))
            {
                var error = profile.ValidateLogin(User, Text, out var login);
                if (error != null) return await Refresh("❌ " + error);

                await SendNowAsync($"⏳ Проверяю логин @{login}…");

                var r = await profile.ChangeLoginAsync(User, login, Ct);
                return r.IsSuccess
                    ? await SetStep(AccountSteps.main, r.Message)
                    : await Refresh(r.Message);
            }

            SetText("🔑 Новый логин\n\n"
                + "Напишите логин сообщением. Он уникальный — по нему вас смогут найти.\n\n"
                + $"• от {s.LoginMinLength} до {s.LoginMaxLength} символов\n"
                + "• латинские буквы, цифры и _, начинается с буквы\n\n"
                + $"Осталось смен сегодня: {profile.LoginChangesLeft(User)}");

            if (AddButton("⬅️ Назад", "back").Is) return await SetStep(AccountSteps.main);

            return Response;
        }
    }
}
