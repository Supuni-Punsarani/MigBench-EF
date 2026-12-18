using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Pilot.PostgreSql.Migrations.S05B
{
    /// <inheritdoc />
    public partial class Change : Migration
    {
        /// <inheritdoc />
        // PILOT VARIANT, EDITED BY HAND: DropColumn + AddColumn instead of the scaffolded rename.
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FullName",
                table: "Products");

            migrationBuilder.AddColumn<string>(
                name: "Name",
                table: "Products",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Name",
                table: "Products");

            migrationBuilder.AddColumn<string>(
                name: "FullName",
                table: "Products",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);
        }
    }
}
