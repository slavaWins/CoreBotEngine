namespace CoreBotEngine.Payments
{
    /// <summary>
    /// Уровень подписки. Чем выше значение — тем больше доступно: проверка HasPlan(Plan2) пропустит Plan2 и Plan3.
    /// Какой тариф какому уровню соответствует — поле Plan у тарифа в Bot:Tariffs.
    /// Несколько тарифов могут иметь один уровень (например, VIP на месяц и VIP на год).
    /// Значения хранить/сравнивать можно — номера не менять.
    /// </summary>
    public enum ESubscriptionPlan
    {
        None = 0,
        Plan1 = 1,
        Plan2 = 2,
        Plan3 = 3,
    }
}
