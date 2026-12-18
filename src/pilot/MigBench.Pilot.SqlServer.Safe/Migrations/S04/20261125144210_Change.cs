using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Pilot.SqlServer.Safe.Migrations.S04;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndexIfNotExistsFromModel(
            name: "IX_Members_Email",
            table: "Members",
            column: "Email",
            unique: true,
            filter: "[Email] IS NOT NULL");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndexIfExists(
            name: "IX_Members_Email",
            table: "Members");
    }
}
