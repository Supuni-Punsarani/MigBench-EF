using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.RN_E3;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumnIfExists(
            name: "LastName",
            table: "Persons",
            newName: "GivenName");

        migrationBuilder.RenameColumnIfExists(
            name: "FirstName",
            table: "Persons",
            newName: "FamilyName");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.RenameColumnIfExists(
            name: "GivenName",
            table: "Persons",
            newName: "LastName");

        migrationBuilder.RenameColumnIfExists(
            name: "FamilyName",
            table: "Persons",
            newName: "FirstName");
    }
}
