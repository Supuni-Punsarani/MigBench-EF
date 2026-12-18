using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.RN_E4;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumnIfExists(
            name: "LegacyCode",
            table: "Accounts");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumnIfNotExistsFromModel(
            operationFactory: static operationBuilder => operationBuilder.AddColumn<string>(
            name: "LegacyCode",
            table: "Accounts",
            type: "character varying(10)",
            maxLength: 10,
            nullable: false,
            defaultValue: ""),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }
}
