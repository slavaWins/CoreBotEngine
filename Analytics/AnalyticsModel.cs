using System.ComponentModel.DataAnnotations;
using Winscore.Contracts;

namespace CoreBotEngine.Analytics
{
    /// <summary>
    /// Счётчик аналитики: одна строка на ключ и день (локальный день бота, Bot:UtcOffsetHours).
    /// Таблица почти не растёт: 10 ключей — не больше 3650 строк в год, сколько бы ни было событий.
    /// </summary>
    [Index(nameof(Key), nameof(Day), IsUnique = true)]
    [Index(nameof(Day))]
    public class AnalyticsModel : IBaseModel
    {
        public long Id { get; set; }

        [MaxLength(64)]
        public string Key { get; set; } = "";

        public DateOnly Day { get; set; }

        public long Value { get; set; }

        public DateTime? CreatedAt { get; set; }
        public DateTime? UpdatedAt { get; set; }
    }
}
