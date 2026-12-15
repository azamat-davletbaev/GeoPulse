using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace GeoPulse.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSodirWellLocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_well_locations",
                table: "well_locations");

            migrationBuilder.AlterColumn<int>(
                name: "well_id",
                table: "well_locations",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");

            migrationBuilder.AddColumn<int>(
                name: "id",
                table: "well_locations",
                type: "integer",
                nullable: false,
                defaultValue: 0)
                .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn);

            migrationBuilder.AddColumn<string>(
                name: "external_id",
                table: "well_locations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "field_name",
                table: "well_locations",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "source_system",
                table: "well_locations",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                defaultValue: "volve");

            migrationBuilder.AddColumn<string>(
                name: "well_name",
                table: "well_locations",
                type: "character varying(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "well_purpose",
                table: "well_locations",
                type: "character varying(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_well_locations",
                table: "well_locations",
                column: "id");

            migrationBuilder.CreateIndex(
                name: "IX_well_locations_source_system_external_id",
                table: "well_locations",
                columns: new[] { "source_system", "external_id" },
                unique: true,
                filter: "external_id IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_well_locations_well_id",
                table: "well_locations",
                column: "well_id",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropPrimaryKey(
                name: "PK_well_locations",
                table: "well_locations");

            migrationBuilder.DropIndex(
                name: "IX_well_locations_source_system_external_id",
                table: "well_locations");

            migrationBuilder.DropIndex(
                name: "IX_well_locations_well_id",
                table: "well_locations");

            migrationBuilder.DropColumn(
                name: "id",
                table: "well_locations");

            migrationBuilder.DropColumn(
                name: "external_id",
                table: "well_locations");

            migrationBuilder.DropColumn(
                name: "field_name",
                table: "well_locations");

            migrationBuilder.DropColumn(
                name: "source_system",
                table: "well_locations");

            migrationBuilder.DropColumn(
                name: "well_name",
                table: "well_locations");

            migrationBuilder.DropColumn(
                name: "well_purpose",
                table: "well_locations");

            migrationBuilder.AlterColumn<int>(
                name: "well_id",
                table: "well_locations",
                type: "integer",
                nullable: false,
                defaultValue: 0,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);

            migrationBuilder.AddPrimaryKey(
                name: "PK_well_locations",
                table: "well_locations",
                column: "well_id");
        }
    }
}
