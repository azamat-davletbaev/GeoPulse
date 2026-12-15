using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GeoPulse.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddSodirPolygonGeometry : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "geometry_geojson",
                table: "sodir_licences",
                type: "jsonb",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "geometry_geojson",
                table: "sodir_fields",
                type: "jsonb",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "geometry_geojson",
                table: "sodir_licences");

            migrationBuilder.DropColumn(
                name: "geometry_geojson",
                table: "sodir_fields");
        }
    }
}
