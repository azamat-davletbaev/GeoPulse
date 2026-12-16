using System.Diagnostics;
using System.Text;
using Confluent.Kafka;

namespace GeoPulse.Messaging
{
    /// <summary>
    /// Распределённый трейсинг поверх Kafka: <see cref="ActivitySource"/> с именем
    /// <c>GeoPulse.Kafka</c> и проброс W3C-контекста (<c>traceparent</c> / <c>tracestate</c>)
    /// через заголовки сообщения.
    /// </summary>
    /// <remarks>
    /// Продюсер стартует спан <see cref="ActivityKind.Producer"/> и внедряет его контекст в
    /// <see cref="Headers"/> (<see cref="StartProducerActivity"/> + <see cref="CreateHeaders"/>),
    /// консьюмер извлекает контекст из заголовков и стартует спан-потомок
    /// (<see cref="ActivityKind.Consumer"/>, <see cref="StartConsumerActivity"/>). Один трейс
    /// связывает ingestion → Kafka → Consumer/CHIngest → PostgreSQL/ClickHouse.
    /// Если трейсинг выключен (у <see cref="ActivitySource"/> нет слушателей — например, не задан
    /// <c>OpenTelemetry:OtlpEndpoint</c>), фабрики спанов возвращают <c>null</c>, а в заголовки
    /// ничего не пишется: накладных расходов нет.
    /// </remarks>
    public static class KafkaTelemetry
    {
        /// <summary>Имя источника спанов (подписывается в Program.cs каждого сервиса).</summary>
        public const string SourceName = "GeoPulse.Kafka";

        /// <summary>Заголовок W3C Trace Context с идентификаторами трейса и спана.</summary>
        public const string TraceParentHeader = "traceparent";

        /// <summary>Заголовок W3C Trace Context с состоянием трейса (trace state).</summary>
        public const string TraceStateHeader = "tracestate";

        /// <summary>Источник activity-спанов Kafka-трейсинга.</summary>
        public static readonly ActivitySource ActivitySource = new(SourceName);

        /// <summary>Стартует спан публикации сообщения в топик (<see cref="ActivityKind.Producer"/>).</summary>
        /// <param name="topic">Топик, в который публикуется сообщение.</param>
        /// <param name="key">Ключ сообщения (для Kafka — NPD-код или имя документа).</param>
        /// <returns>Спан либо <c>null</c>, если трейсинг выключен.</returns>
        public static Activity? StartProducerActivity(string topic, string? key)
        {
            var activity = ActivitySource.StartActivity($"publish {topic}", ActivityKind.Producer);
            if (activity is null)
            {
                return null;
            }

            activity.SetTag("messaging.system", "kafka");
            activity.SetTag("messaging.operation", "publish");
            activity.SetTag("messaging.destination.name", topic);
            if (key is not null)
            {
                activity.SetTag("messaging.kafka.message.key", key);
            }

            return activity;
        }

        /// <summary>
        /// Стартует спан обработки сообщения (<see cref="ActivityKind.Consumer"/>), продолжая трейс
        /// из заголовков сообщения. Если заголовков с контекстом нет, спан становится корнем трейса.
        /// </summary>
        /// <param name="topic">Топик, из которого прочитано сообщение.</param>
        /// <param name="headers">Заголовки сообщения (могут отсутствовать).</param>
        /// <param name="key">Ключ сообщения для тега <c>messaging.kafka.message.key</c>.</param>
        /// <returns>Спан либо <c>null</c>, если трейсинг выключен.</returns>
        public static Activity? StartConsumerActivity(string topic, Headers? headers, string? key = null)
        {
            var parent = Extract(headers);
            var activity = parent == default
                ? ActivitySource.StartActivity($"process {topic}", ActivityKind.Consumer)
                : ActivitySource.StartActivity($"process {topic}", ActivityKind.Consumer, parent);
            if (activity is null)
            {
                return null;
            }

            activity.SetTag("messaging.system", "kafka");
            activity.SetTag("messaging.operation", "process");
            activity.SetTag("messaging.destination.name", topic);
            if (key is not null)
            {
                activity.SetTag("messaging.kafka.message.key", key);
            }

            return activity;
        }

        /// <summary>Создаёт заголовки сообщения с внедрённым контекстом <paramref name="activity"/>.</summary>
        /// <param name="activity">Спан публикации; по умолчанию — <see cref="Activity.Current"/>.</param>
        public static Headers CreateHeaders(Activity? activity = null)
        {
            var headers = new Headers();
            Inject(headers, activity);
            return headers;
        }

        /// <summary>
        /// Внедряет W3C-контекст <paramref name="activity"/> в заголовки сообщения.
        /// Без активного спана заголовки не изменяются.
        /// </summary>
        /// <param name="headers">Заголовки, которые уйдут в Kafka.</param>
        /// <param name="activity">Спан публикации; по умолчанию — <see cref="Activity.Current"/>.</param>
        public static void Inject(Headers headers, Activity? activity = null)
        {
            activity ??= Activity.Current;
            if (activity is null)
            {
                return;
            }

            // Формат W3C Trace Context: version-traceid-spanid-flags; flags=01 — спан записан.
            var flags = activity.Recorded ? "01" : "00";
            var traceParent = $"00-{activity.TraceId.ToHexString()}-{activity.SpanId.ToHexString()}-{flags}";

            headers.Remove(TraceParentHeader);
            headers.Add(TraceParentHeader, Encoding.UTF8.GetBytes(traceParent));

            if (!string.IsNullOrEmpty(activity.TraceStateString))
            {
                headers.Remove(TraceStateHeader);
                headers.Add(TraceStateHeader, Encoding.UTF8.GetBytes(activity.TraceStateString));
            }
        }

        /// <summary>
        /// Извлекает W3C-контекст из заголовков сообщения.
        /// При отсутствии или некорректном заголовке возвращает <c>default</c> (корень нового трейса).
        /// </summary>
        /// <param name="headers">Заголовки сообщения (могут отсутствовать).</param>
        public static ActivityContext Extract(Headers? headers)
        {
            if (headers is null || !headers.TryGetLastBytes(TraceParentHeader, out var raw) || raw.Length == 0)
            {
                return default;
            }

            string? traceState = null;
            if (headers.TryGetLastBytes(TraceStateHeader, out var rawState) && rawState.Length > 0)
            {
                traceState = Encoding.UTF8.GetString(rawState);
            }

            var traceParent = Encoding.UTF8.GetString(raw);
            return ActivityContext.TryParse(traceParent, traceState, out var context) ? context : default;
        }
    }
}
