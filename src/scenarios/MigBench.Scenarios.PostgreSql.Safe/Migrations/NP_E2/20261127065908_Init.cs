using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.NP_E2;

/// <inheritdoc />
public partial class Init : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTableIfNotExists(
            name: "Rates",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                Value = table.Column<decimal>(type: "numeric(12,6)", precision: 12, scale: 6, nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Rates", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTableIfExists(
            name: "Rates");
    }
}
