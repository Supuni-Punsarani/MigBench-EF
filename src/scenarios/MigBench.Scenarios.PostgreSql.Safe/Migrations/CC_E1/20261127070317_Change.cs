using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.CC_E1;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateCompositeIndexIfNotExistsFromModel(
            name: "IX_People_FirstName_LastName",
            table: "People",
            columns: ["FirstName", "LastName"],
            unique: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndexIfExists(
            name: "IX_People_FirstName_LastName",
            table: "People");
    }
}
