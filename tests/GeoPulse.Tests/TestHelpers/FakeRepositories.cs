namespace GeoPulse.Tests.TestHelpers;

/// <summary>In-memory подмена IWellRepository для контрактных тестов API.</summary>
internal sealed class FakeWellRepository : IWellRepository
{
    private readonly List<Well> _wells;
    private readonly List<WellLocation> _locations;

    public FakeWellRepository(IEnumerable<Well>? wells = null, IEnumerable<WellLocation>? locations = null)
    {
        _wells = wells?.ToList() ?? new List<Well>();
        _locations = locations?.ToList() ?? new List<WellLocation>();
    }

    public Task<Well?> GetByIdAsync(int id, CancellationToken cancellationToken = default) =>
        Task.FromResult(_wells.FirstOrDefault(well => well.Id == id));

    public Task<Well?> GetByNpdWellBoreCodeAsync(int npdWellBoreCode, CancellationToken cancellationToken = default) =>
        Task.FromResult(_wells.FirstOrDefault(well => well.NpdWellBoreCode == npdWellBoreCode));

    public Task<IReadOnlyList<Well>> GetAllAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<Well>>(_wells);

    public Task<IReadOnlyList<WellLocation>> GetAllWithLocationsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<WellLocation>>(_locations);
}

/// <summary>In-memory подмена IWellTrajectoryRepository для контрактных тестов траекторий.</summary>
internal sealed class FakeWellTrajectoryRepository : IWellTrajectoryRepository
{
    private readonly IReadOnlyList<WellTrajectory> _trajectories;

    public FakeWellTrajectoryRepository(IEnumerable<WellTrajectory>? trajectories = null)
    {
        _trajectories = trajectories?.ToList() ?? new List<WellTrajectory>();
    }

    public Task<IReadOnlyList<WellTrajectory>> GetByWellIdAsync(int wellId, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<WellTrajectory>>(
            // Контракт репозитория совпадает с реальной реализацией (EF): точки строго по возрастанию MD.
            _trajectories.OrderBy(item => item.Md).ToList());
}

/// <summary>In-memory подмена IDailyProductionRepository: пустые ответы для контрактных тестов.</summary>
internal sealed class FakeDailyProductionRepository : IDailyProductionRepository
{
    public Task<PagedResult<DailyProduction>> GetPageAsync(int wellId, DailyProductionQuery query, CancellationToken cancellationToken = default) =>
        Task.FromResult(new PagedResult<DailyProduction>());

    public Task<DailyProduction?> GetByDateAsync(int wellId, DateOnly date, CancellationToken cancellationToken = default) =>
        Task.FromResult<DailyProduction?>(null);

    public Task<ProductionCoverage?> GetCoverageAsync(int wellId, CancellationToken cancellationToken = default) =>
        Task.FromResult<ProductionCoverage?>(null);
}

/// <summary>In-memory подмена IMonthlyProductionReader для тестов загрузки отчётов и аналитики.</summary>
internal sealed class FakeMonthlyProductionReader : IMonthlyProductionReader
{
    private readonly IReadOnlyList<MonthlyProduction> _monthly;
    private readonly ProductionSummary _summary;

    public FakeMonthlyProductionReader(
        IEnumerable<MonthlyProduction>? monthly = null,
        ProductionSummary? summary = null)
    {
        _monthly = monthly?.ToList() ?? new List<MonthlyProduction>();
        _summary = summary ?? new ProductionSummary();
    }

    public Task<IReadOnlyList<MonthlyProduction>> GetMonthlyByWellAsync(
        int wellId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<MonthlyProduction>>(
            _monthly.Where(item => item.WellId == wellId).ToList());

    public Task<IReadOnlyList<MonthlyProduction>> GetAllMonthlyAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_monthly);

    public Task<ProductionSummary> GetSummaryAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_summary);
}

/// <summary>Подмена пробы БД для тестов /health: доступность задаётся в конструкторе.</summary>
internal sealed class FakeDatabaseHealthProbe : IDatabaseHealthProbe
{
    private readonly bool _available;

    public FakeDatabaseHealthProbe(bool available = true)
    {
        _available = available;
    }

    public Task<bool> CanConnectAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_available);
}

/// <summary>In-memory подмена ISodirPolygonRepository для контрактных тестов /api/sodir.</summary>
internal sealed class FakeSodirPolygonRepository : ISodirPolygonRepository
{
    private readonly IReadOnlyList<SodirLicenceGeometry> _licences;
    private readonly IReadOnlyList<SodirFieldGeometry> _fields;

    public FakeSodirPolygonRepository(
        IEnumerable<SodirLicenceGeometry>? licences = null,
        IEnumerable<SodirFieldGeometry>? fields = null)
    {
        _licences = licences?.ToList() ?? new List<SodirLicenceGeometry>();
        _fields = fields?.ToList() ?? new List<SodirFieldGeometry>();
    }

    public Task<IReadOnlyList<SodirLicenceGeometry>> GetLicencePolygonsAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(_licences);

    public Task<IReadOnlyList<SodirFieldGeometry>> GetFieldPolygonsAsync(
        CancellationToken cancellationToken = default) =>
        Task.FromResult(_fields);
}

/// <summary>In-memory подмена ISodirWellboreLocationRepository для контрактных тестов /api/sodir/wellbores.</summary>
internal sealed class FakeSodirWellboreLocationRepository : ISodirWellboreLocationRepository
{
    private readonly IReadOnlyList<SodirWellboreLocation> _wellbores;

    public FakeSodirWellboreLocationRepository(IEnumerable<SodirWellboreLocation>? wellbores = null)
    {
        _wellbores = wellbores?.ToList() ?? new List<SodirWellboreLocation>();
    }

    public Task<IReadOnlyList<SodirWellboreLocation>> GetWellboresAsync(
        string? fieldName,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SodirWellboreLocation> result = string.IsNullOrWhiteSpace(fieldName)
            ? _wellbores
            : _wellbores.Where(item => item.FieldName == fieldName).ToList();
        return Task.FromResult(result);
    }
}

/// <summary>In-memory подмена ISodirWellboreRepository (справочник стволов SODIR) для MCP-тестов.</summary>
internal sealed class FakeSodirWellboreRepository : ISodirWellboreRepository
{
    private readonly IReadOnlyList<SodirWellbore> _wellbores;

    public FakeSodirWellboreRepository(IEnumerable<SodirWellbore>? wellbores = null)
    {
        _wellbores = wellbores?.ToList() ?? new List<SodirWellbore>();
    }

    public Task<IReadOnlyList<SodirWellbore>> GetByFieldAsync(
        string? fieldName,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<SodirWellbore> result = string.IsNullOrWhiteSpace(fieldName)
            ? _wellbores
            : _wellbores
                .Where(item => string.Equals(item.Field, fieldName, StringComparison.OrdinalIgnoreCase))
                .ToList();
        return Task.FromResult(result);
    }
}

/// <summary>In-memory подмена ISodirWellboreReader: карточка ствола по имени (регистр не важен) или коду НПД.</summary>
internal sealed class FakeSodirWellboreReader : ISodirWellboreReader
{
    private readonly IReadOnlyList<WellboreInfo> _wellbores;

    public FakeSodirWellboreReader(IEnumerable<WellboreInfo>? wellbores = null)
    {
        _wellbores = wellbores?.ToList() ?? new List<WellboreInfo>();
    }

    public Task<WellboreInfo?> GetWellboreInfoAsync(
        string wellboreQuery,
        CancellationToken cancellationToken = default)
    {
        var query = (wellboreQuery ?? string.Empty).Trim();
        var isCode = int.TryParse(query, out var code);
        var match = _wellbores.FirstOrDefault(info =>
            string.Equals(info.WellboreName, query, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(info.WellName, query, StringComparison.OrdinalIgnoreCase) ||
            (isCode && info.NpdWellBoreCode == code));
        return Task.FromResult(match);
    }
}

/// <summary>In-memory подмена ISodirLicenceReader: карточка лицензии по имени (регистр и префикс PL не важны) или коду НПД.</summary>
internal sealed class FakeSodirLicenceReader : ISodirLicenceReader
{
    private readonly IReadOnlyList<LicenceInfo> _licences;

    public FakeSodirLicenceReader(IEnumerable<LicenceInfo>? licences = null)
    {
        _licences = licences?.ToList() ?? new List<LicenceInfo>();
    }

    public Task<LicenceInfo?> GetLicenceInfoAsync(
        string licenceQuery,
        CancellationToken cancellationToken = default)
    {
        var query = (licenceQuery ?? string.Empty).Trim();
        if (query.StartsWith("PL ", StringComparison.OrdinalIgnoreCase))
        {
            query = query[3..].Trim();
        }

        var isCode = int.TryParse(query, out var code);
        var match = _licences.FirstOrDefault(info =>
            string.Equals(info.Name, query, StringComparison.OrdinalIgnoreCase) ||
            (isCode && info.NpdidLicence == code));
        return Task.FromResult(match);
    }
}

/// <summary>In-memory подмена ISodirCatalogReader: агрегаты по месторождениям/лицензиям для MCP-тестов.</summary>
internal sealed class FakeSodirCatalogReader : ISodirCatalogReader
{
    private static readonly SodirFieldsSummary EmptyFields = new(
        0,
        new Dictionary<string, int>(),
        0,
        0,
        0,
        Array.Empty<SodirFieldSummaryItem>());

    private static readonly SodirLicencesSummary EmptyLicences = new(
        0,
        0,
        0,
        new Dictionary<string, int>(),
        Array.Empty<SodirLicenceOperatorCount>(),
        Array.Empty<SodirLicenceOperatorCount>(),
        Array.Empty<SodirLicenceSummaryItem>());

    private readonly SodirFieldsSummary _fields;
    private readonly SodirLicencesSummary _licences;

    public FakeSodirCatalogReader(
        SodirFieldsSummary? fields = null,
        SodirLicencesSummary? licences = null)
    {
        _fields = fields ?? EmptyFields;
        _licences = licences ?? EmptyLicences;
    }

    public Task<SodirFieldsSummary> GetFieldsSummaryAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_fields);

    public Task<SodirLicencesSummary> GetLicencesSummaryAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult(_licences);
}
