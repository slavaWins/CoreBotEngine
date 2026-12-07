using CoreBotEngine.Ai;
using CoreBotEngine.Commons;
using CoreBotEngine.Configs;
using CoreBotEngine.Data.Models;
using CoreBotEngine.Data.Repositories;
using System.Text;
using System.Text.RegularExpressions;

namespace CoreBotEngine.Profile
{
    /// <summary> Результат смены имени/логина </summary>
    public class ProfileChangeResult
    {
        public bool IsSuccess { get; init; }

        /// <summary> Готовый текст для юзера (и при успехе, и при отказе) </summary>
        public string Message { get; init; } = "";

        /// <summary> Новое значение (уже нормализованное) </summary>
        public string? Value { get; init; }

        public static ProfileChangeResult Ok(string value, string message) => new() { IsSuccess = true, Value = value, Message = message };
        public static ProfileChangeResult Fail(string message) => new() { IsSuccess = false, Message = message };
    }

    /// <summary>
    /// Публичное имя и логин игрока: проверка формата, лимит смен в сутки, модерация (ContentModerationService).
    /// Меняет поля юзера — движок сохранит юзера после ответа рума.
    ///   var r = await profile.ChangePublicNameAsync(User, Text, Ct);
    ///   return r.IsSuccess ? await SetStep(0, r.Message) : await Refresh(r.Message);
    /// UI — AccountRoom ("⚙️ Аккаунт").
    /// </summary>
    public partial class ProfileService(ProfileSettings settings, ContentModerationService moderation, BotUserRepository users)
    {
        public ProfileSettings Settings => settings;

        #region Публичное имя

        public bool CanChangePublicName => settings.PublicNameChangeEnabled;

        /// <summary> Сколько смен имени осталось сегодня </summary>
        public int PublicNameChangesLeft(BotUserModel user)
        {
            var used = user.PublicNameChangesDay == BotTime.LocalToday ? user.PublicNameChangesCount : 0;
            return Math.Max(0, settings.PublicNameChangesPerDay - used);
        }

        /// <summary> Нормализует и проверяет формат имени без AI. null — ок, иначе текст ошибки </summary>
        public string? ValidatePublicName(BotUserModel user, string input, out string normalized)
        {
            normalized = NormalizeSpaces(input);

            if (!settings.PublicNameChangeEnabled) return "Смена имени сейчас недоступна.";
            if (PublicNameChangesLeft(user) <= 0) return LimitMessage("имя", settings.PublicNameChangesPerDay);

            if (normalized.Length < settings.PublicNameMinLength || normalized.Length > settings.PublicNameMaxLength)
                return $"Имя должно быть от {settings.PublicNameMinLength} до {settings.PublicNameMaxLength} символов.";

            if (!PublicNameRegex().IsMatch(normalized))
                return "В имени можно использовать только буквы, цифры, пробел, точку, дефис и _.";

            if (!normalized.Any(char.IsLetter)) return "В имени должна быть хотя бы одна буква.";

            if (string.Equals(normalized, user.PublicName, StringComparison.Ordinal)) return "Это и так ваше имя 🙂";

            return null;
        }

        /// <summary> Сменить публичное имя: формат -> лимит -> модерация -> сохранить в юзера. Неудачная попытка лимит не тратит </summary>
        public async Task<ProfileChangeResult> ChangePublicNameAsync(BotUserModel user, string input, CancellationToken ct = default)
        {
            var error = ValidatePublicName(user, input, out var name);
            if (error != null) return ProfileChangeResult.Fail(error);

            var check = await moderation.CheckAsync(name, EModerationKind.PublicName, ct);
            if (!check.IsAllowed) return ProfileChangeResult.Fail(check.UserMessage);

            var today = BotTime.LocalToday;
            if (user.PublicNameChangesDay != today)
            {
                user.PublicNameChangesDay = today;
                user.PublicNameChangesCount = 0;
            }

            user.PublicNameChangesCount++;
            var old = user.PublicName;
            user.PublicName = name;

            Log.Information("[Profile] user #{UserId} name: {Old} -> {New}", user.Id, old ?? "-", name);

            return ProfileChangeResult.Ok(name, $"✅ Теперь вас зовут «{name}»");
        }

        #endregion

        #region Логин

        public bool CanChangeLogin => settings.LoginChangeEnabled;

        public int LoginChangesLeft(BotUserModel user)
        {
            var used = user.LoginChangesDay == BotTime.LocalToday ? user.LoginChangesCount : 0;
            return Math.Max(0, settings.LoginChangesPerDay - used);
        }

        /// <summary> Нормализует (trim, нижний регистр, без @) и проверяет формат логина без AI и БД. null — ок </summary>
        public string? ValidateLogin(BotUserModel user, string input, out string normalized)
        {
            normalized = (input ?? "").Trim().TrimStart('@').ToLowerInvariant();

            if (!settings.LoginChangeEnabled) return "Смена логина сейчас недоступна.";
            if (LoginChangesLeft(user) <= 0) return LimitMessage("логин", settings.LoginChangesPerDay);

            if (normalized.Length < settings.LoginMinLength || normalized.Length > settings.LoginMaxLength)
                return $"Логин должен быть от {settings.LoginMinLength} до {settings.LoginMaxLength} символов.";

            if (!LoginRegex().IsMatch(normalized))
                return "Логин: латинские буквы, цифры и _, начинается с буквы.";

            if (normalized == user.Login) return "Это и так ваш логин 🙂";

            return null;
        }

        /// <summary> Сменить логин: формат -> лимит -> занятость -> модерация -> сохранить в юзера </summary>
        public async Task<ProfileChangeResult> ChangeLoginAsync(BotUserModel user, string input, CancellationToken ct = default)
        {
            var error = ValidateLogin(user, input, out var login);
            if (error != null) return ProfileChangeResult.Fail(error);

            if (await users.IsLoginTakenAsync(login, user.Id, ct)) return ProfileChangeResult.Fail("Этот логин уже занят 😕");

            var check = await moderation.CheckAsync(login, EModerationKind.Login, ct);
            if (!check.IsAllowed) return ProfileChangeResult.Fail(check.UserMessage);

            var today = BotTime.LocalToday;
            if (user.LoginChangesDay != today)
            {
                user.LoginChangesDay = today;
                user.LoginChangesCount = 0;
            }

            user.LoginChangesCount++;
            var old = user.Login;
            user.Login = login;

            Log.Information("[Profile] user #{UserId} login: {Old} -> {New}", user.Id, old ?? "-", login);

            return ProfileChangeResult.Ok(login, $"✅ Ваш логин теперь @{login}");
        }

        #endregion

        private static string LimitMessage(string what, int perDay) =>
            $"Сменить {what} можно {perDay} {Times(perDay)} в сутки — на сегодня всё. Попробуйте завтра.";

        private static string Times(int n)
        {
            var n100 = n % 100;
            var n10 = n % 10;
            if (n100 is >= 11 and <= 14) return "раз";
            return n10 is >= 2 and <= 4 ? "раза" : "раз";
        }

        /// <summary> Trim + схлопнуть пробелы ("  Вася   Пупкин " -> "Вася Пупкин") </summary>
        public static string NormalizeSpaces(string? input)
        {
            var sb = new StringBuilder();
            foreach (var c in (input ?? "").Trim())
            {
                var ch = char.IsWhiteSpace(c) ? ' ' : c;
                if (ch == ' ' && sb.Length > 0 && sb[^1] == ' ') continue;
                sb.Append(ch);
            }
            return sb.ToString();
        }

        [GeneratedRegex(@"^[\p{L}\p{N}][\p{L}\p{N} ._\-]*$")]
        private static partial Regex PublicNameRegex();

        [GeneratedRegex(@"^[a-z][a-z0-9_]*$")]
        private static partial Regex LoginRegex();
    }
}
