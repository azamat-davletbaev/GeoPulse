using System.Text.Json;
using GeoPulse.Core.Events;

namespace GeoPulse.Messaging
{
    /// <summary>
    /// Единый разбор сообщений отдельного топика SODIR (sodir-ingest) — параллельно
    /// <see cref="EventClassifier"/>, который остаётся жёстко привязанным к Volve-топику
    /// production-daily. Так контур Volve не затрагивается новыми типами событий.
    /// </summary>
    public static class SodirEventClassifier
    {
        /// <summary>Разбирает тело сообщения в <see cref="SodirClassifiedEvent"/>.</summary>
        /// <param name="raw">Тело сообщения (JSON).</param>
        public static SodirClassifiedEvent Classify(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                return SodirClassifiedEvent.Invalid(DlqReasons.EmptyMessage);
            }

            EventHeader header;
            try
            {
                header = JsonSerializer.Deserialize<EventHeader>(raw, MessagingJson.Options) ?? new EventHeader();
            }
            catch (JsonException)
            {
                return SodirClassifiedEvent.Invalid(DlqReasons.Malformed);
            }

            if (header.SchemaVersion != EventTypes.SchemaVersion)
            {
                return SodirClassifiedEvent.Invalid(DlqReasons.UnknownSchemaVersion);
            }

            switch (header.EventType)
            {
                case EventTypes.SodirWellbore:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<SodirWellboreEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.Wellbore, evt.Data, null, null, null, null, null, null, null, null, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableSodirWellbore);
                        }
                    }

                case EventTypes.SodirFieldProductionMonthly:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<SodirFieldProductionMonthlyEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.FieldProductionMonthly, null, evt.Data, null, null, null, null, null, null, null, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableSodirFieldProductionMonthly);
                        }
                    }

                case EventTypes.SodirFieldDescription:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<SodirFieldDescriptionEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.FieldDescription, null, null, evt.Data, null, null, null, null, null, null, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableSodirFieldDescription);
                        }
                    }

                case EventTypes.SodirField:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<SodirFieldEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.Field, null, null, null, evt.Data, null, null, null, null, null, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableSodirField);
                        }
                    }

                case EventTypes.SodirLicence:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<SodirLicenceEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.Licence, null, null, null, null, evt.Data, null, null, null, null, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableSodirLicence);
                        }
                    }

                case EventTypes.SodirWellboreFormationTop:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<SodirWellboreFormationTopEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.WellboreFormationTop, null, null, null, null, null, evt.Data, null, null, null, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableSodirWellboreFormationTop);
                        }
                    }

                case EventTypes.SodirLicencePolygon:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<SodirLicencePolygonEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.LicencePolygon, null, null, null, null, null, null, evt.Data, null, null, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableSodirLicencePolygon);
                        }
                    }

                case EventTypes.SodirFieldPolygon:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<SodirFieldPolygonEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.FieldPolygon, null, null, null, null, null, null, null, evt.Data, null, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableSodirFieldPolygon);
                        }
                    }

                case EventTypes.ReportDocument:
                    {
                        try
                        {
                            var evt = JsonSerializer.Deserialize<ReportDocumentEvent>(raw, MessagingJson.Options);
                            return evt?.Data is null
                                ? SodirClassifiedEvent.Invalid(DlqReasons.MissingData)
                                : new SodirClassifiedEvent(SodirMessageKind.ReportDocument, null, null, null, null, null, null, null, null, evt.Data, null);
                        }
                        catch (JsonException)
                        {
                            return SodirClassifiedEvent.Invalid(DlqReasons.UnparseableReportDocument);
                        }
                    }

                default:
                    return SodirClassifiedEvent.Invalid(DlqReasons.UnknownEventTypeFor(header.EventType));
            }
        }
    }
}
