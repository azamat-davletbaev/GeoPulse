using System.Collections.Concurrent;
using GeoPulse.Core.Models;
using Microsoft.Extensions.Caching.Memory;

namespace GeoPulse.WebAPI.Analytics
{
    /// <summary>
    /// Кэширующая обёртка над читателем аналитики (<see cref="IMonthlyProductionReader"/>,
    /// реализация — ClickHouse). Решает проблему, из-за которой параллельные запросы к
    /// /api/Analytics/* упирались в лимит памяти ClickHouse (Code 241) на VPS с 3 ГБ RAM:
    ///   * cache stampede — при N одновременных cold-запросах по одному ключу реальный SQL
    ///     выполняется ровно один раз, остальные N-1 ждут тот же <see cref="Task{TResult}"/>;
    ///   * конкурентность — <see cref="SemaphoreSlim"/> (2 слота) ограничивает число
    ///     одновременно выполняющихся SQL-запросов к ClickHouse, даже для разных wellId.
    /// Результаты хранятся в <see cref="IMemoryCache"/> с коротким TTL (по умолчанию 30 с).
    /// </summary>
    public sealed class CachedMonthlyProductionReader : IMonthlyProductionReader
    {
        private static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(30);

        private readonly IMonthlyProductionReader _inner;
        private readonly IMemoryCache _cache;
        private readonly TimeSpan _ttl;

        /// <summary>
        /// Глобальный (для этой обёртки) лимит одновременных SQL-запросов к ClickHouse.
        /// Один экземпляр-синглтон в DI => один семафор на всё приложение.
        /// </summary>
        private readonly SemaphoreSlim _semaphore = new(2, 2);

        /// <summary>
        /// In-flight запросы по ключу кэша. <see cref="ConcurrentDictionary{TKey,TValue}.GetOrAdd(TKey, Func{TKey, TValue})"/>
        /// атомарен: по одному ключу создаётся ровно один <see cref="Lazy{T}"/>, а все остальные
        /// ждут его <see cref="Lazy{T}.Value"/> — тот же Task, что выполняет SQL.
        /// </summary>
        private readonly ConcurrentDictionary<string, Lazy<Task<object>>> _inFlight = new();

        /// <summary>Конструктор.</summary>
        /// <param name="inner">Реальный читатель аналитики (ClickHouse).</param>
        /// <param name="cache">In-memory кэш результатов.</param>
        /// <param name="ttl">Время жизни записи; по умолчанию 30 секунд.</param>
        public CachedMonthlyProductionReader(IMonthlyProductionReader inner, IMemoryCache cache, TimeSpan? ttl = null)
        {
            _inner = inner;
            _cache = cache;
            _ttl = ttl ?? DefaultTtl;
        }

        /// <inheritdoc />
        public Task<IReadOnlyList<MonthlyProduction>> GetMonthlyByWellAsync(
            int wellId,
            CancellationToken cancellationToken = default) =>
            GetOrCreateAsync(
                $"analytics:monthly:well:{wellId}",
                () => _inner.GetMonthlyByWellAsync(wellId, CancellationToken.None),
                cancellationToken);

        /// <inheritdoc />
        public Task<IReadOnlyList<MonthlyProduction>> GetAllMonthlyAsync(CancellationToken cancellationToken = default) =>
            GetOrCreateAsync(
                "analytics:monthly:all",
                () => _inner.GetAllMonthlyAsync(CancellationToken.None),
                cancellationToken);

        /// <inheritdoc />
        public Task<ProductionSummary> GetSummaryAsync(CancellationToken cancellationToken = default) =>
            GetOrCreateAsync(
                "analytics:summary",
                () => _inner.GetSummaryAsync(CancellationToken.None),
                cancellationToken);

        private async Task<TResult> GetOrCreateAsync<TResult>(
            string key,
            Func<Task<TResult>> factory,
            CancellationToken cancellationToken)
            where TResult : class
        {
            if (_cache.TryGetValue(key, out TResult? cached))
            {
                return cached!;
            }

            // Атомарная дедупликация по ключу: фабрика Lazy запускается не более одного раза,
            // поэтому из 100 одновременных cold-запросов реальный SQL уходит только из одного.
            var lazy = _inFlight.GetOrAdd(
                key,
                _ => new Lazy<Task<object>>(
                    () => ExecuteUnderSemaphoreAsync(async () =>
                    {
                        var result = await factory();
                        _cache.Set(key, result, _ttl);
                        return (object)result;
                    }),
                    LazyThreadSafetyMode.ExecutionAndPublication));

            try
            {
                // WaitAsync ждёт чужой Task, но отменяется по токену запроса, не отменяя сам SQL.
                return (TResult)await lazy.Value.WaitAsync(cancellationToken);
            }
            finally
            {
                // Убираем только свой Lazy; если его уже сменил новый запрос после истечения TTL —
                // TryRemove по паре (ключ, значение) не тронет чужой.
                _inFlight.TryRemove(KeyValuePair.Create(key, lazy));
            }
        }

        private async Task<TResult> ExecuteUnderSemaphoreAsync<TResult>(Func<Task<TResult>> factory)
        {
            await _semaphore.WaitAsync();
            try
            {
                return await factory();
            }
            finally
            {
                _semaphore.Release();
            }
        }
    }
}
