using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.SN_E1;

/// <inheritdoc />
public partial class Init : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTableIfNotExists(
            name: "Codes",
            columns: table => new
            {
                Id = table.Column<int>(type: "integer", nullable: false),
                Code = table.Column<string>(type: "character varying(100)", unicode: false, maxLength: 100, nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_Codes", x => x.Id);
            });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTableIfExists(
            name: "Codes");
    }
}
