using GeoPulse.Core.Models;
using GeoPulse.Infrastructure.Entities;
using Microsoft.EntityFrameworkCore;

namespace GeoPulse.Infrastructure
{
    /// <summary>Контекст EF Core основной БД GeoPulse (PostgreSQL).</summary>
    public class CoreDbContext : DbContext
    {
        /// <summary>Конструктор.</summary>
        public CoreDbContext(DbContextOptions<CoreDbContext> options) : base(options)
        {
        }

        /// <summary>Скважины.</summary>
        public DbSet<WellEntity> Wells => Set<WellEntity>();

        /// <summary>Суточная добыча.</summary>
        public DbSet<DailyProductionEntity> DailyProduction => Set<DailyProductionEntity>();

        /// <summary>Координаты устьев скважин.</summary>
        public DbSet<WellLocationEntity> WellLocations => Set<WellLocationEntity>();

        /// <summary>Замеры траекторий стволов.</summary>
        public DbSet<WellTrajectoryEntity> WellTrajectories => Set<WellTrajectoryEntity>();

        /// <summary>Метаданные траекторий (забой TD).</summary>
        public DbSet<WellTrajectoryMetaEntity> WellTrajectoryMeta => Set<WellTrajectoryMetaEntity>();

        /// <summary>Справочник стволов SODIR (development + exploration).</summary>
        public DbSet<SodirWellboreEntity> SodirWellbores => Set<SodirWellboreEntity>();

        /// <summary>Справочник месторождений SODIR (field.csv).</summary>
        public DbSet<SodirFieldEntity> SodirFields => Set<SodirFieldEntity>();

        /// <summary>Справочник лицензий SODIR (licence.csv).</summary>
        public DbSet<SodirLicenceEntity> SodirLicences => Set<SodirLicenceEntity>();

        /// <summary>Литостратиграфические горизонты стволов SODIR (wellbore_formation_top.csv).</summary>
        public DbSet<SodirWellboreFormationTopEntity> SodirWellboreFormationTops => Set<SodirWellboreFormationTopEntity>();

        /// <inheritdoc />
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            base.OnModelCreating(modelBuilder);

            modelBuilder.Entity<WellEntity>(builder =>
            {
                builder.ToTable("wells");
                builder.HasKey(well => well.Id);
                builder.Property(well => well.NpdWellBoreCode).IsRequired();
                builder.HasIndex(well => well.NpdWellBoreCode).IsUnique();
                builder.Property(well => well.Name).HasMaxLength(100).IsRequired();
                builder.Property(well => well.Field).HasMaxLength(100);
                builder.Property(well => well.Type).HasMaxLength(20);
            });

            modelBuilder.Entity<DailyProductionEntity>(builder =>
            {
                builder.ToTable("daily_production");
                builder.HasKey(item => item.Id);
                builder.Property(item => item.Date).IsRequired();
                builder.HasIndex(item => new { item.WellId, item.Date }).IsUnique();
                builder.HasOne(item => item.Well)
                    .WithMany(well => well.DailyProduction)
                    .HasForeignKey(item => item.WellId)
                    .HasConstraintName("fk_daily_production_wells")
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<WellLocationEntity>(builder =>
            {
                builder.ToTable("well_locations");
                builder.HasKey(location => location.Id);
                builder.Property(location => location.SourceSystem)
                    .HasMaxLength(32)
                    .IsRequired()
                    .HasDefaultValue(WellLocationSourceSystems.Volve);
                builder.Property(location => location.ExternalId).HasMaxLength(64);
                builder.Property(location => location.WellName).HasMaxLength(128);
                builder.Property(location => location.FieldName).HasMaxLength(128);
                builder.Property(location => location.WellPurpose).HasMaxLength(64);
                builder.Property(location => location.Latitude).IsRequired();
                builder.Property(location => location.Longitude).IsRequired();
                builder.Property(location => location.Source).HasColumnType("text").IsRequired();
                // Уникальность well_id сохраняет ON CONFLICT (well_id) для Volve (сид/консьюмер):
                // PostgreSQL считает NULL-значения различными, поэтому строки SODIR не конфликтуют.
                builder.HasIndex(location => location.WellId).IsUnique();
                // Частичный уникальный индекс для идемпотентных апсертов SODIR.
                builder.HasIndex(location => new { location.SourceSystem, location.ExternalId })
                    .IsUnique()
                    .HasFilter("external_id IS NOT NULL");
                builder.HasOne(location => location.Well)
                    .WithOne(well => well.WellLocation)
                    .HasForeignKey<WellLocationEntity>(location => location.WellId)
                    .HasConstraintName("fk_well_locations_wells")
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<WellTrajectoryEntity>(builder =>
            {
                builder.ToTable("well_trajectories");
                builder.HasKey(item => new { item.WellId, item.Md });
                builder.Property(item => item.Tvd).IsRequired();
                builder.Property(item => item.Inclination).IsRequired();
                builder.Property(item => item.Azimuth).IsRequired();
                builder.Property(item => item.Easting).IsRequired();
                builder.Property(item => item.Northing).IsRequired();
                builder.HasOne(item => item.Well)
                    .WithMany(well => well.WellTrajectories)
                    .HasForeignKey(item => item.WellId)
                    .HasConstraintName("fk_well_trajectories_wells")
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<WellTrajectoryMetaEntity>(builder =>
            {
                builder.ToTable("well_trajectory_meta");
                builder.HasKey(meta => meta.WellId);
                builder.HasOne(meta => meta.Well)
                    .WithOne(well => well.WellTrajectoryMeta)
                    .HasForeignKey<WellTrajectoryMetaEntity>(meta => meta.WellId)
                    .HasConstraintName("fk_well_trajectory_meta_wells")
                    .OnDelete(DeleteBehavior.Cascade);
            });

            modelBuilder.Entity<SodirWellboreEntity>(builder =>
            {
                builder.ToTable("sodir_wellbores");
                builder.HasKey(wellbore => wellbore.Id);
                builder.Property(wellbore => wellbore.NpdWellBoreCode).IsRequired();
                builder.HasIndex(wellbore => wellbore.NpdWellBoreCode).IsUnique();
                builder.Property(wellbore => wellbore.WellboreName).HasMaxLength(200).IsRequired();
                builder.Property(wellbore => wellbore.WellName).HasMaxLength(200).IsRequired();
                builder.Property(wellbore => wellbore.Operator).HasMaxLength(200).IsRequired();
                builder.Property(wellbore => wellbore.ProductionLicence).HasMaxLength(50);
                builder.Property(wellbore => wellbore.Status).HasMaxLength(50);
                builder.Property(wellbore => wellbore.Purpose).HasMaxLength(50);
                builder.Property(wellbore => wellbore.Content).HasMaxLength(50);
                builder.Property(wellbore => wellbore.WellType).HasMaxLength(50);
                builder.Property(wellbore => wellbore.Category).HasMaxLength(20).IsRequired();
                builder.Property(wellbore => wellbore.Field).HasMaxLength(100);
                builder.Property(wellbore => wellbore.Discovery).HasMaxLength(200);
                builder.Property(wellbore => wellbore.GeodeticDatum).HasMaxLength(50);
                builder.Property(wellbore => wellbore.MainArea).HasMaxLength(100);
                builder.Property(wellbore => wellbore.DrillingFacility).HasMaxLength(200);
            });

            modelBuilder.Entity<SodirFieldEntity>(builder =>
            {
                builder.ToTable("sodir_fields");
                builder.HasKey(field => field.Id);
                builder.Property(field => field.NpdidField).IsRequired();
                builder.HasIndex(field => field.NpdidField).IsUnique();
                builder.Property(field => field.FieldName).HasMaxLength(200).IsRequired();
                builder.Property(field => field.CompanyLongName).HasMaxLength(200);
                builder.Property(field => field.CurrentActivityStatus).HasMaxLength(100);
                builder.Property(field => field.DiscoveryWellboreName).HasMaxLength(100);
                builder.Property(field => field.MainArea).HasMaxLength(100);
                builder.Property(field => field.OwnerKind).HasMaxLength(100);
                builder.Property(field => field.OwnerName).HasMaxLength(200);
                builder.Property(field => field.MainSupplyBase).HasMaxLength(100);
                builder.Property(field => field.HcType).HasMaxLength(50);
                builder.Property(field => field.FactPageUrl).HasMaxLength(300);
                builder.Property(field => field.FactMapUrl).HasMaxLength(300);
                builder.Property(field => field.GeometryGeoJson).HasColumnType("jsonb");
            });

            modelBuilder.Entity<SodirLicenceEntity>(builder =>
            {
                builder.ToTable("sodir_licences");
                builder.HasKey(licence => licence.Id);
                builder.Property(licence => licence.NpdidLicence).IsRequired();
                builder.HasIndex(licence => licence.NpdidLicence).IsUnique();
                builder.Property(licence => licence.Name).HasMaxLength(50).IsRequired();
                builder.Property(licence => licence.LicensingActivityName).HasMaxLength(100);
                builder.Property(licence => licence.MainArea).HasMaxLength(100);
                builder.Property(licence => licence.Status).HasMaxLength(50);
                builder.Property(licence => licence.Stratigraphical).HasMaxLength(50);
                builder.Property(licence => licence.PhaseCurrent).HasMaxLength(100);
                builder.Property(licence => licence.PartitionFrom).HasMaxLength(50);
                builder.Property(licence => licence.AdditAreaTo).HasMaxLength(50);
                builder.Property(licence => licence.FactPageUrl).HasMaxLength(300);
                builder.Property(licence => licence.FactMapUrl).HasMaxLength(300);
                builder.Property(licence => licence.GeometryGeoJson).HasColumnType("jsonb");
            });

            modelBuilder.Entity<SodirWellboreFormationTopEntity>(builder =>
            {
                builder.ToTable("sodir_wellbore_formation_tops");
                builder.HasKey(top => top.Id);
                builder.Property(top => top.WellboreName).HasMaxLength(200).IsRequired();
                builder.Property(top => top.Name).HasMaxLength(200).IsRequired();
                builder.Property(top => top.Level).HasMaxLength(50);
                builder.Property(top => top.ParentName).HasMaxLength(200);
                // Композитный натуральный ключ: (npd_well_bore_code, top_depth, bottom_depth, name).
                builder.HasIndex(top => new { top.NpdWellBoreCode, top.TopDepth, top.BottomDepth, top.Name }).IsUnique();
            });

            ApplySnakeCaseNames(modelBuilder);

            // Авто-snake_case превращает "GeoJson" в "geo_json"; чтобы колонка называлась
            // единообразно geometry_geojson, фиксируем имя явно после авто-переименования.
            modelBuilder.Entity<SodirFieldEntity>()
                .Property(field => field.GeometryGeoJson)
                .HasColumnName("geometry_geojson");
            modelBuilder.Entity<SodirLicenceEntity>()
                .Property(licence => licence.GeometryGeoJson)
                .HasColumnName("geometry_geojson");
        }

        /// <summary>Приводит имена колонок к snake_case.</summary>
        private static void ApplySnakeCaseNames(ModelBuilder modelBuilder)
        {
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    property.SetColumnName(ToSnakeCase(property.Name));
                }
            }
        }

        private static string ToSnakeCase(string name)
        {
            var builder = new System.Text.StringBuilder(name.Length + 8);
            for (var i = 0; i < name.Length; i++)
            {
                var current = name[i];
                if (char.IsUpper(current) && i > 0)
                {
                    var previous = name[i - 1];
                    var nextIsLower = i + 1 < name.Length && char.IsLower(name[i + 1]);
                    if (char.IsLower(previous) || char.IsDigit(previous) || (char.IsUpper(previous) && nextIsLower))
                    {
                        builder.Append('_');
                    }
                }

                builder.Append(char.ToLowerInvariant(current));
            }

            return builder.ToString();
        }
    }
}
