namespace GeoPulse.Tests.Integration;

/// <summary>
/// Интеграционные тесты адаптеров MCP-портов <see cref="ISodirWellboreReader"/> и
/// <see cref="ISodirLicenceReader"/> на реальном PostgreSQL (Testcontainers + EF Core):
/// поиск ствола по имени и коду НПД, горизонты по возрастанию <c>TopDepth</c> (до 15),
/// поиск лицензии с префиксом PL и ведущими нулями, связанные стволы/месторождения/открытия.
/// </summary>
[Collection("integration")]
[Trait("Category", "Integration")]
public sealed class SodirObjectReadersTests
{
    private readonly GeoPulseContainersFixture _fixture;

    public SodirObjectReadersTests(GeoPulseContainersFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task GetWellboreInfoAsync_ByNameAndCode_ReturnsCardWithTopFifteenFormationTops()
    {
        await using (var db = _fixture.CreateDbContext())
        {
            db.SodirWellbores.Add(new SodirWellboreEntity
            {
                NpdWellBoreCode = 9301,
                WellboreName = "25/11-8",
                WellName = "25/11-8",
                Operator = "Esso Exploration and Production Norway A/S",
                ProductionLicence = "001",
                Status = "APPRAISAL",
                Purpose = "P&A",
                Content = "OIL",
                WellType = "EXPLORATION",
                Category = "exploration",
                Field = "BALDER",
                Discovery = "25/11-1 Balder",
                EntryDate = new DateOnly(1979, 9, 8),
                CompletionDate = new DateOnly(1979, 10, 16),
                WaterDepth = 77,
                TotalDepth = 1950,
                FinalVerticalDepth = 1950,
                DrillingFacility = "DYVI ALPHA"
            });
            for (var index = 0; index < 17; index++)
            {
                db.SodirWellboreFormationTops.Add(new SodirWellboreFormationTopEntity
                {
                    NpdWellBoreCode = 9301,
                    WellboreName = "25/11-8",
                    Name = $"UNIT {index:D2}",
                    Level = "FORMATION",
                    ParentName = "ROGALAND GP",
                    TopDepth = 1600 - (index * 10),
                    BottomDepth = 1605 - (index * 10)
                });
            }

            // Горизонты чужого ствола не должны попасть в карточку.
            db.SodirWellboreFormationTops.Add(new SodirWellboreFormationTopEntity
            {
                NpdWellBoreCode = 9302,
                WellboreName = "29/3-1",
                Name = "FOREIGN UNIT",
                Level = "FORMATION",
                TopDepth = 1,
                BottomDepth = 2
            });
            await db.SaveChangesAsync();
        }

        using var provider = BuildProvider();
        var reader = new SodirWellboreReader(provider.GetRequiredService<IServiceScopeFactory>());

        var byName = await reader.GetWellboreInfoAsync(" 25/11-8 ");
        var byCode = await reader.GetWellboreInfoAsync("9301");

        Assert.NotNull(byName);
        Assert.NotNull(byCode);
        Assert.Equal(9301, byName.NpdWellBoreCode);
        Assert.Equal(9301, byCode.NpdWellBoreCode);
        Assert.Equal("BALDER", byName.Field);
        Assert.Equal("25/11-1 Balder", byName.Discovery);
        Assert.Equal("001", byName.ProductionLicence);
        Assert.Equal("Esso Exploration and Production Norway A/S", byName.Operator);
        Assert.Equal("APPRAISAL", byName.Status);
        Assert.Equal("OIL", byName.Content);
        Assert.Equal("EXPLORATION", byName.WellType);
        Assert.Equal("exploration", byName.Category);
        Assert.Equal(77, byName.WaterDepth);
        Assert.Equal(1950, byName.TotalDepthMd);
        Assert.Equal(1950, byName.FinalVerticalDepthTvd);
        Assert.Equal("DYVI ALPHA", byName.DrillingFacility);
        Assert.Equal(new DateOnly(1979, 9, 8), byName.EntryDate);
        Assert.Equal(new DateOnly(1979, 10, 16), byName.CompletionDate);
        // Возвращаются первые 15 горизонтов по возрастанию TopDepth (1000, 1010, ... 1140).
        Assert.Equal(15, byName.FormationTops.Count);
        Assert.Equal("UNIT 16", byName.FormationTops[0].Name);
        Assert.Equal(1600 - (16 * 10), byName.FormationTops[0].TopDepth);
        Assert.Equal(byName.FormationTops.OrderBy(top => top.TopDepth).Select(top => top.TopDepth),
            byName.FormationTops.Select(top => top.TopDepth));
        Assert.DoesNotContain(byName.FormationTops, top => top.Name == "FOREIGN UNIT");
    }

    [Fact]
    public async Task GetWellboreInfoAsync_ExactNameBeatsLongerNameWithSamePrefix()
    {
        await using (var db = _fixture.CreateDbContext())
        {
            db.SodirWellbores.Add(new SodirWellboreEntity
            {
                NpdWellBoreCode = 9311,
                WellboreName = "17/4-10",
                WellName = "17/4-10",
                Operator = "Company A",
                Category = "exploration"
            });
            db.SodirWellbores.Add(new SodirWellboreEntity
            {
                NpdWellBoreCode = 9312,
                WellboreName = "17/4-1",
                WellName = "17/4-1",
                Operator = "Company B",
                Category = "exploration"
            });
            await db.SaveChangesAsync();
        }

        using var provider = BuildProvider();
        var reader = new SodirWellboreReader(provider.GetRequiredService<IServiceScopeFactory>());

        var info = await reader.GetWellboreInfoAsync("17/4-1");

        Assert.NotNull(info);
        Assert.Equal(9312, info.NpdWellBoreCode);
        Assert.Equal("17/4-1", info.WellboreName);
        Assert.Empty(info.FormationTops);
    }

    [Fact]
    public async Task GetLicenceInfoAsync_ByPlPrefixedName_ReturnsLinkedFieldsDiscoveriesAndWellbores()
    {
        await using (var db = _fixture.CreateDbContext())
        {
            db.SodirLicences.Add(new SodirLicenceEntity
            {
                NpdidLicence = 98723979,
                Name = "1174 S",
                LicensingActivityName = "TFO2022",
                MainArea = "North sea",
                Status = "ACTIVE",
                Stratigraphical = "YES OR PARTLY",
                DateGranted = new DateOnly(2023, 2, 17),
                DateValidTo = new DateOnly(2030, 2, 17),
                OriginalArea = 430,
                CurrentArea = 430,
                PhaseCurrent = "INITIAL"
            });
            db.SodirWellbores.Add(new SodirWellboreEntity
            {
                NpdWellBoreCode = 9321,
                WellboreName = "16/4-14",
                WellName = "16/4-14",
                Operator = "Equinor Energy AS",
                ProductionLicence = "1174 S",
                Category = "exploration",
                Field = "BALDER",
                Discovery = "25/11-1 Balder"
            });
            db.SodirWellbores.Add(new SodirWellboreEntity
            {
                NpdWellBoreCode = 9322,
                WellboreName = "25/11-8",
                WellName = "25/11-8",
                Operator = "Equinor Energy AS",
                ProductionLicence = "1174 S",
                Category = "exploration",
                Field = "BALDER"
            });
            // Ствол чужой лицензии не должен попасть в связи.
            db.SodirWellbores.Add(new SodirWellboreEntity
            {
                NpdWellBoreCode = 9323,
                WellboreName = "18/9-2",
                WellName = "18/9-2",
                Operator = "Other Operator",
                ProductionLicence = "001",
                Category = "exploration",
                Field = "TROLL"
            });
            await db.SaveChangesAsync();
        }

        using var provider = BuildProvider();
        var reader = new SodirLicenceReader(provider.GetRequiredService<IServiceScopeFactory>());

        var byName = await reader.GetLicenceInfoAsync("1174 s");
        var byPlPrefix = await reader.GetLicenceInfoAsync("PL 1174 S");
        var byNpdid = await reader.GetLicenceInfoAsync("98723979");

        Assert.NotNull(byName);
        Assert.NotNull(byPlPrefix);
        Assert.NotNull(byNpdid);
        foreach (var info in new[] { byName, byPlPrefix, byNpdid })
        {
            Assert.Equal("1174 S", info.Name);
            Assert.Equal("TFO2022", info.LicensingActivityName);
            Assert.Equal("ACTIVE", info.Status);
            Assert.Equal(new DateOnly(2023, 2, 17), info.DateGranted);
            Assert.Equal(new DateOnly(2030, 2, 17), info.DateValidTo);
            Assert.Equal(430, info.CurrentArea);
            Assert.Equal("INITIAL", info.PhaseCurrent);
            Assert.Equal("Equinor Energy AS", info.Operator);
            Assert.Equal(2, info.WellboreCount);
            Assert.Equal(new[] { "BALDER" }, info.Fields);
            Assert.Equal(new[] { "25/11-1 Balder" }, info.Discoveries);
            Assert.Equal(new[] { "16/4-14", "25/11-8" }, info.SampleWellbores);
        }
    }

    [Fact]
    public async Task GetLicenceInfoAsync_ZeroPaddedLicenceName_MatchesUnpaddedQuery()
    {
        await using (var db = _fixture.CreateDbContext())
        {
            db.SodirLicences.Add(new SodirLicenceEntity
            {
                NpdidLicence = 987655,
                Name = "007",
                Status = "ACTIVE"
            });
            await db.SaveChangesAsync();
        }

        using var provider = BuildProvider();
        var reader = new SodirLicenceReader(provider.GetRequiredService<IServiceScopeFactory>());

        var info = await reader.GetLicenceInfoAsync("PL 7");

        Assert.NotNull(info);
        Assert.Equal("007", info.Name);
        Assert.Equal(0, info.WellboreCount);
        Assert.Null(info.Operator);
        Assert.Empty(info.Fields);
    }

    [Fact]
    public async Task Readers_UnknownQueries_ReturnNull()
    {
        using var provider = BuildProvider();
        var wellbores = new SodirWellboreReader(provider.GetRequiredService<IServiceScopeFactory>());
        var licences = new SodirLicenceReader(provider.GetRequiredService<IServiceScopeFactory>());

        Assert.Null(await wellbores.GetWellboreInfoAsync("99/99-9"));
        Assert.Null(await wellbores.GetWellboreInfoAsync("   "));
        Assert.Null(await licences.GetLicenceInfoAsync("9999 Z"));
        Assert.Null(await licences.GetLicenceInfoAsync(""));
    }

    private ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddDbContext<CoreDbContext>(options => options.UseNpgsql(_fixture.PostgresConnectionString));
        return services.BuildServiceProvider();
    }
}
