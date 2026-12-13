using GeoPulse.Core.Events;

namespace GeoPulse.Messaging
{
    /// <summary>Тип распознанного входящего сообщения топика sodir-ingest.</summary>
    public enum SodirMessageKind
    {
        /// <summary>Событие sodir.wellbore.</summary>
        Wellbore,

        /// <summary>Событие sodir.field.production.monthly.</summary>
        FieldProductionMonthly,

        /// <summary>Событие sodir.field.description.</summary>
        FieldDescription,

        /// <summary>Сообщение не распознано и подлежит отбраковке в DLQ.</summary>
        Invalid
    }

    /// <summary>
    /// Результат разбора сообщения SODIR: тип, десериализованные данные одного из типов
    /// и причина отбраковки (null для валидных событий).
    /// </summary>
    public sealed record SodirClassifiedEvent(
        SodirMessageKind Kind,
        SodirWellboreData? Wellbore,
        SodirFieldProductionMonthlyData? FieldProductionMonthly,
        SodirFieldDescriptionData? FieldDescription,
        string? Error)
    {
        /// <summary>Нераспознанное сообщение с причиной отбраковки из <see cref="DlqReasons"/>.</summary>
        public static SodirClassifiedEvent Invalid(string reason) =>
            new(SodirMessageKind.Invalid, null, null, null, reason);
    }
}
