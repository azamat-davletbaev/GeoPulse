using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GeoPulse.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSodirWellbores : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sodir_wellbores",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    npd_well_bore_code = table.Column<int>(type: "integer", nullable: false),
                    wellbore_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    well_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    @operator = table.Column<string>(name: "operator", type: "character varying(200)", maxLength: 200, nullable: false),
                    production_licence = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    purpose = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    content = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    well_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    field = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    discovery = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    entry_date = table.Column<DateOnly>(type: "date", nullable: true),
                    completion_date = table.Column<DateOnly>(type: "date", nullable: true),
                    kelly_bush_elevation = table.Column<double>(type: "double precision", nullable: true),
                    water_depth = table.Column<double>(type: "double precision", nullable: true),
                    kick_off_point = table.Column<double>(type: "double precision", nullable: true),
                    final_vertical_depth = table.Column<double>(type: "double precision", nullable: true),
                    total_depth = table.Column<double>(type: "double precision", nullable: true),
                    geodetic_datum = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    latitude = table.Column<double>(type: "double precision", nullable: true),
                    longitude = table.Column<double>(type: "double precision", nullable: true),
                    main_area = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    drilling_facility = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sodir_wellbores", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sodir_wellbores_npd_well_bore_code",
                table: "sodir_wellbores",
                column: "npd_well_bore_code",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sodir_wellbores");
        }
    }
}
