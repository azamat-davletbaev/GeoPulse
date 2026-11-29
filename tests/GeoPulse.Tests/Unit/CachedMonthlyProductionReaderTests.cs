using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Options;

namespace GeoPulse.Tests.Unit;

/// <summary>
/// Юнит-тесты кэш-слоя CachedMonthlyProductionReader: повторные вызовы в пределах TTL не
/// доходят до ClickHouse, cold-stampede выполняет один SQL, а SemaphoreSlim(2,2) ограничивает
/// конкурентность реальных запросов даже для разных wellId. Внутренний читатель подменён счётчиком.
/// </summary>
public sealed class CachedMonthlyProductionReaderTests
{
    private static IMemoryCache CreateCache() =>
        new MemoryCache(Options.Create(new MemoryCacheOptions()));

    [Fact]
    public async Task GetSummaryAsync_SecondCallWithinTtl_ServedFromCache()
    {
        var inner = new CountingReader();
        var reader = new CachedMonthlyProductionReader(inner, CreateCache());

        var first = await reader.GetSummaryAsync();
        var second = await reader.GetSummaryAsync();

        Assert.Same(first, second);
        Assert.Equal(1, inner.SummaryCalls);
    }

    [Fact]
    public async Task GetSummaryAsync_ColdStampede_RunsSingleInnerCall()
    {
        var inner = new CountingReader(delay: TimeSpan.FromMilliseconds(100));
        var reader = new CachedMonthlyProductionReader(inner, CreateCache());

        var results = await Task.WhenAll(
            Enumerable.Range(0, 100).Select(_ => reader.GetSummaryAsync()));

        Assert.Equal(1, inner.SummaryCalls);
        Assert.All(results, result => Assert.Same(results[0], result));
    }

    [Fact]
    public async Task ConcurrentRequests_DifferentWells_LimitedToTwoSimultaneousQueries()
    {
        var inner = new CountingReader(delay: TimeSpan.FromMilliseconds(100));
        var reader = new CachedMonthlyProductionReader(inner, CreateCache());

        await Task.WhenAll(
            Enumerable.Range(1, 20).Select(wellId => reader.GetMonthlyByWellAsync(wellId)));

        Assert.Equal(20, inner.MonthlyCalls);
        Assert.True(inner.MaxConcurrency <= 2, $"Ожидалось не более 2 одновременных запросов, факт {inner.MaxConcurrency}.");
        Assert.True(inner.MaxConcurrency >= 2, $"Ожидалась фактическая конкуренция, факт {inner.MaxConcurrency}.");
    }

    [Fact]
    public async Task GetSummaryAsync_AfterTtlExpiry_InvokesInnerAgain()
    {
        var inner = new CountingReader();
        var reader = new CachedMonthlyProductionReader(inner, CreateCache(), TimeSpan.FromMilliseconds(100));

        _ = await reader.GetSummaryAsync();
        await Task.Delay(150);
        _ = await reader.GetSummaryAsync();

        Assert.Equal(2, inner.SummaryCalls);
    }

    /// <summary>Подмена читателя: считает вызовы и пик одновременности без обращения к БД.</summary>
    private sealed class CountingReader : IMonthlyProductionReader
    {
        private readonly TimeSpan _delay;
        private readonly object _gate = new();
        private int _summaryCalls;
        private int _monthlyCalls;
        private int _current;
        private int _max;

        public CountingReader(TimeSpan? delay = null) => _delay = delay ?? TimeSpan.Zero;

        public int SummaryCalls => _summaryCalls;
        public int MonthlyCalls => _monthlyCalls;
        public int MaxConcurrency => _max;

        public Task<IReadOnlyList<MonthlyProduction>> GetMonthlyByWellAsync(
            int wellId,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _monthlyCalls);
            return TrackAsync(
                () => (IReadOnlyList<MonthlyProduction>)new List<MonthlyProduction>
                {
                    new() { WellId = wellId, Year = 2016, Month = 1, OilVolSum = wellId }
                },
                cancellationToken);
        }

        public Task<IReadOnlyList<MonthlyProduction>> GetAllMonthlyAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _monthlyCalls);
            return TrackAsync(() => (IReadOnlyList<MonthlyProduction>)new List<MonthlyProduction>(), cancellationToken);
        }

        public Task<ProductionSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _summaryCalls);
            return TrackAsync(() => new ProductionSummary { TotalOilVol = 100, TotalDays = 1 }, cancellationToken);
        }

        private async Task<T> TrackAsync<T>(Func<T> produce, CancellationToken cancellationToken)
        {
            var current = Interlocked.Increment(ref _current);
            lock (_gate)
            {
                if (current > _max)
                {
                    _max = current;
                }
            }

            try
            {
                if (_delay > TimeSpan.Zero)
                {
                    await Task.Delay(_delay, cancellationToken);
                }

                return produce();
            }
            finally
            {
                Interlocked.Decrement(ref _current);
            }
        }
    }
}
