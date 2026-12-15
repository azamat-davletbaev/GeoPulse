using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GeoPulse.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSodirFieldsLicencesFormationTops : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "sodir_fields",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    npdid_field = table.Column<int>(type: "integer", nullable: false),
                    field_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    company_long_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    current_activity_status = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    discovery_wellbore_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    discovery_wellbore_completion_date = table.Column<DateOnly>(type: "date", nullable: true),
                    main_area = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    owner_kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    owner_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    main_supply_base = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    hc_type = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    npdid_owner = table.Column<int>(type: "integer", nullable: true),
                    npdid_wellbore = table.Column<int>(type: "integer", nullable: true),
                    npdid_company = table.Column<int>(type: "integer", nullable: true),
                    fact_page_url = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    fact_map_url = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    date_updated = table.Column<DateOnly>(type: "date", nullable: true),
                    date_updated_max = table.Column<DateOnly>(type: "date", nullable: true),
                    date_sync_npd = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sodir_fields", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sodir_licences",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    npdid_licence = table.Column<int>(type: "integer", nullable: false),
                    name = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    licensing_activity_name = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    main_area = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    status = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    stratigraphical = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    date_granted = table.Column<DateOnly>(type: "date", nullable: true),
                    date_valid_to = table.Column<DateOnly>(type: "date", nullable: true),
                    original_area = table.Column<double>(type: "double precision", nullable: true),
                    current_area = table.Column<double>(type: "double precision", nullable: true),
                    phase_current = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    partition_from = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    npdid_partition_from = table.Column<int>(type: "integer", nullable: true),
                    addit_area_to = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    npdid_addit_area_to = table.Column<int>(type: "integer", nullable: true),
                    fact_page_url = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    fact_map_url = table.Column<string>(type: "character varying(300)", maxLength: 300, nullable: true),
                    date_updated = table.Column<DateOnly>(type: "date", nullable: true),
                    date_updated_max = table.Column<DateOnly>(type: "date", nullable: true),
                    date_sync_npd = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sodir_licences", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "sodir_wellbore_formation_tops",
                columns: table => new
                {
                    id = table.Column<int>(type: "integer", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    npd_well_bore_code = table.Column<int>(type: "integer", nullable: false),
                    wellbore_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    top_depth = table.Column<double>(type: "double precision", nullable: false),
                    bottom_depth = table.Column<double>(type: "double precision", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    level = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: true),
                    parent_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    npdid_litho_strat = table.Column<int>(type: "integer", nullable: true),
                    npdid_litho_strat_parent = table.Column<int>(type: "integer", nullable: true),
                    wellbore_updated_date = table.Column<DateOnly>(type: "date", nullable: true),
                    date_sync_npd = table.Column<DateOnly>(type: "date", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_sodir_wellbore_formation_tops", x => x.id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_sodir_fields_npdid_field",
                table: "sodir_fields",
                column: "npdid_field",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sodir_licences_npdid_licence",
                table: "sodir_licences",
                column: "npdid_licence",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_sodir_wellbore_formation_tops_npd_well_bore_code_top_depth_~",
                table: "sodir_wellbore_formation_tops",
                columns: new[] { "npd_well_bore_code", "top_depth", "bottom_depth", "name" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "sodir_fields");

            migrationBuilder.DropTable(
                name: "sodir_licences");

            migrationBuilder.DropTable(
                name: "sodir_wellbore_formation_tops");
        }
    }
}
