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

        /// <summary>Событие sodir.field (справочник месторождения).</summary>
        Field,

        /// <summary>Событие sodir.licence (справочник лицензии).</summary>
        Licence,

        /// <summary>Событие sodir.wellbore.formation.top (литостратиграфия ствола).</summary>
        WellboreFormationTop,

        /// <summary>Событие sodir.licence.polygon (геометрия лицензии).</summary>
        LicencePolygon,

        /// <summary>Событие sodir.field.polygon (контур месторождения).</summary>
        FieldPolygon,

        /// <summary>Событие report.document (чанк текстового отчёта Volve для RAG).</summary>
        ReportDocument,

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
        SodirFieldData? Field,
        SodirLicenceData? Licence,
        SodirWellboreFormationTopData? FormationTop,
        SodirLicencePolygonData? LicencePolygon,
        SodirFieldPolygonData? FieldPolygon,
        ReportDocumentData? ReportDocument,
        string? Error)
    {
        /// <summary>Нераспознанное сообщение с причиной отбраковки из <see cref="DlqReasons"/>.</summary>
        public static SodirClassifiedEvent Invalid(string reason) =>
            new(SodirMessageKind.Invalid, null, null, null, null, null, null, null, null, null, reason);
    }
}
