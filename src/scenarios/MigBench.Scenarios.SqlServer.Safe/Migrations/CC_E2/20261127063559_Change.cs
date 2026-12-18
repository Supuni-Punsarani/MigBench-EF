using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.SqlServer.Safe.Migrations.CC_E2;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndexIfNotExistsFromModel(
            name: "IX_Devices_Serial",
            table: "Devices",
            column: "Serial",
            unique: true,
            filter: "[Serial] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndexIfExists(
            name: "IX_Devices_Serial",
            table: "Devices");
    }
}
