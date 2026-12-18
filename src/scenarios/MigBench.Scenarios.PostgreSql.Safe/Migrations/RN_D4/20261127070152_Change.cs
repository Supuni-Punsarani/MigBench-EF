using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.RN_D4;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumnIfExists(
            name: "MiddleName",
            table: "Users");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumnIfNotExistsFromModel(
            operationFactory: static operationBuilder => operationBuilder.AddColumn<string>(
            name: "MiddleName",
            table: "Users",
            type: "character varying(50)",
            maxLength: 50,
            nullable: true),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }
}
