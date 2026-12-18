using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.RN_E1;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKeyIfExists(
            name: "PK_Products",
            table: "Products");

        migrationBuilder.RenameTableIfExists(
            name: "Products",
            newName: "Items");

        migrationBuilder.AddPrimaryKeyIfNotExists(
            name: "PK_Items",
            table: "Items",
            columns: ["Id"],
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropPrimaryKeyIfExists(
            name: "PK_Items",
            table: "Items");

        migrationBuilder.RenameTableIfExists(
            name: "Items",
            newName: "Products");

        migrationBuilder.AddPrimaryKeyIfNotExists(
            name: "PK_Products",
            table: "Products",
            columns: ["Id"],
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }
}
