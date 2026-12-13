namespace GeoPulse.Core.Events
{
    /// <summary>Событие описания месторождения SODIR для RAG (sodir.field.description).</summary>
    public sealed record SodirFieldDescriptionEvent
    {
        public string EventType { get; init; } = EventTypes.SodirFieldDescription;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public SodirFieldDescriptionData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события sodir.field.description (field_description.csv).
    /// Чанкование и генерация эмбеддингов выполняются потребителем (SodirCHIngestWorker).
    /// </summary>
    public sealed class SodirFieldDescriptionData
    {
        /// <summary>Имя месторождения (fldName).</summary>
        public string FieldName { get; set; } = string.Empty;

        /// <summary>Заголовок раздела (fldDescriptionHeading): Reservoir, Development и т.п.</summary>
        public string Heading { get; set; } = string.Empty;

        /// <summary>Полный текст описания (fldDescriptionText).</summary>
        public string Text { get; set; } = string.Empty;

        /// <summary>Код месторождения НПД (fldNpdidField).</summary>
        public int NpdidField { get; set; }

        /// <summary>Дата обновления описания (fldDescriptionDateUpdated).</summary>
        public DateOnly? DateUpdated { get; set; }
    }
}
