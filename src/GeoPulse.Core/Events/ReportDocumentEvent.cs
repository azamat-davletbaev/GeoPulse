namespace GeoPulse.Core.Events
{
    /// <summary>
    /// Событие фрагмента текстового отчёта Volve для RAG (report.document). Один event —
    /// один чанк: чанкование выполняется на этапе импорта, чтобы сообщения Kafka оставались
    /// небольшими (крупные PDF вроде Volve PUD не помещаются в один message).
    /// </summary>
    public sealed record ReportDocumentEvent
    {
        public string EventType { get; init; } = EventTypes.ReportDocument;

        public int SchemaVersion { get; init; } = EventTypes.SchemaVersion;

        public ReportDocumentData Data { get; init; } = new();
    }

    /// <summary>
    /// Данные события report.document: один чанк повествовательного отчёта с метаданными
    /// для payload Qdrant (source_type, field_name, well_name, heading, content, source_ref).
    /// </summary>
    public sealed class ReportDocumentData
    {
        /// <summary>Тип источника (well_summary, field_report, plan_report).</summary>
        public string SourceType { get; set; } = string.Empty;

        /// <summary>Имя месторождения (обычно VOLVE).</summary>
        public string FieldName { get; set; } = string.Empty;

        /// <summary>Имя ствола, если отчёт привязан к скважине (иначе пусто).</summary>
        public string WellName { get; set; } = string.Empty;

        /// <summary>Заголовок/название документа.</summary>
        public string Heading { get; set; } = string.Empty;

        /// <summary>Текст чанка.</summary>
        public string Content { get; set; } = string.Empty;

        /// <summary>Стабильная ссылка на чанк (включает индекс чанка) для детерминированного PointId.</summary>
        public string SourceRef { get; set; } = string.Empty;

        /// <summary>Порядковый номер чанка в документе.</summary>
        public int ChunkIndex { get; set; }
    }
}
