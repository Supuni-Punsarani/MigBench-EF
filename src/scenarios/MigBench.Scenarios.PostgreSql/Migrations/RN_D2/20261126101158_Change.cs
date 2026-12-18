using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Migrations.RN_D2
{
    // EDITED BY HAND (dropAdd)
    /// <inheritdoc />
    public partial class Change : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "FullName", table: "Products");

            migrationBuilder.AddColumn<string>(name: "Name", table: "Products", type: "character varying(100)", maxLength: 100, nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(name: "Name", table: "Products");

            migrationBuilder.AddColumn<string>(name: "FullName", table: "Products", type: "character varying(100)", maxLength: 100, nullable: true);
        }
    }
}
