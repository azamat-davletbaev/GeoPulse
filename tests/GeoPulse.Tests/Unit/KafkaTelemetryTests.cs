using System.Diagnostics;
using System.Text;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты проброса W3C-контекста трейсинга через заголовки Kafka (<see cref="KafkaTelemetry"/>):
/// продюсер пишет <c>traceparent</c>/<c>tracestate</c>, консьюмер продолжает тот же трейс,
/// а при выключенном трейсинге (нет слушателей <see cref="ActivitySource"/>) заголовки не меняются.
/// </summary>
public sealed class KafkaTelemetryTests
{
    private const string Topic = "production-daily";

    [Fact]
    public void Inject_WithoutActivity_DoesNotWriteHeaders()
    {
        var headers = new Headers();

        KafkaTelemetry.Inject(headers, activity: null);

        Assert.Empty(headers);
    }

    [Fact]
    public void Inject_ThenExtract_RoundtripsTraceIdAndSpanId()
    {
        using var listener = Listen();
        using var activity = KafkaTelemetry.StartProducerActivity(Topic, "5351");
        Assert.NotNull(activity);

        var headers = KafkaTelemetry.CreateHeaders(activity);

        Assert.True(headers.TryGetLastBytes(KafkaTelemetry.TraceParentHeader, out var raw));
        Assert.Equal(
            $"00-{activity!.TraceId.ToHexString()}-{activity.SpanId.ToHexString()}-01",
            Encoding.UTF8.GetString(raw));

        var extracted = KafkaTelemetry.Extract(headers);
        Assert.Equal(activity.TraceId, extracted.TraceId);
        Assert.Equal(activity.SpanId, extracted.SpanId);
    }

    [Fact]
    public void Inject_WritesTraceState_WhenActivityHasOne()
    {
        using var listener = Listen();
        using var activity = KafkaTelemetry.StartProducerActivity(Topic, "5351");
        Assert.NotNull(activity);
        activity!.TraceStateString = "vendor=value";

        var headers = KafkaTelemetry.CreateHeaders(activity);

        Assert.True(headers.TryGetLastBytes(KafkaTelemetry.TraceStateHeader, out var raw));
        Assert.Equal("vendor=value", Encoding.UTF8.GetString(raw));
        Assert.Equal("vendor=value", KafkaTelemetry.Extract(headers).TraceState);
    }

    [Fact]
    public void ConsumerSpan_ContinuesTraceFromHeaders()
    {
        using var listener = Listen();

        ActivityTraceId traceId;
        ActivitySpanId producerSpanId;
        Headers headers;
        using (var producer = KafkaTelemetry.StartProducerActivity(Topic, "5351"))
        {
            Assert.NotNull(producer);
            traceId = producer!.TraceId;
            producerSpanId = producer.SpanId;
            headers = KafkaTelemetry.CreateHeaders(producer);
        }

        using var consumer = KafkaTelemetry.StartConsumerActivity(Topic, headers, "5351");

        Assert.NotNull(consumer);
        Assert.Equal(ActivityKind.Consumer, consumer!.Kind);
        Assert.Equal(traceId, consumer.TraceId);
        Assert.Equal(producerSpanId, consumer.ParentSpanId);
    }

    [Fact]
    public void ConsumerSpan_WithoutHeaders_StartsNewRootTrace()
    {
        using var listener = Listen();

        using var consumer = KafkaTelemetry.StartConsumerActivity(Topic, headers: null, key: "5351");

        Assert.NotNull(consumer);
        Assert.Equal(default(ActivitySpanId), consumer!.ParentSpanId);
    }

    [Fact]
    public void Extract_MissingOrBrokenHeader_ReturnsDefault()
    {
        Assert.Equal(default(ActivityContext), KafkaTelemetry.Extract(null));

        var broken = new Headers
        {
            { KafkaTelemetry.TraceParentHeader, Encoding.UTF8.GetBytes("not-a-traceparent") }
        };
        Assert.Equal(default(ActivityContext), KafkaTelemetry.Extract(broken));
    }

    [Fact]
    public void StartActivities_WithoutListeners_ReturnNull()
    {
        Assert.Null(KafkaTelemetry.StartProducerActivity(Topic, "5351"));
        Assert.Null(KafkaTelemetry.StartConsumerActivity(Topic, headers: null, key: "5351"));
    }

    /// <summary>Включает слушатель спанов <see cref="KafkaTelemetry"/> на время теста.</summary>
    private static ActivityListener Listen()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == KafkaTelemetry.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            SampleUsingParentId = (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllDataAndRecorded
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
