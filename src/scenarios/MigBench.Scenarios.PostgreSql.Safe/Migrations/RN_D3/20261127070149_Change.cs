using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.RN_D3;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumnIfExists(
            name: "FullName",
            table: "Customers");

        migrationBuilder.AddColumnIfNotExistsFromModel(
            operationFactory: static operationBuilder => operationBuilder.AddColumn<string>(
            name: "DisplayName",
            table: "Customers",
            type: "character varying(80)",
            maxLength: 80,
            nullable: true),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumnIfExists(
            name: "DisplayName",
            table: "Customers");

        migrationBuilder.AddColumnIfNotExistsFromModel(
            operationFactory: static operationBuilder => operationBuilder.AddColumn<string>(
            name: "FullName",
            table: "Customers",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }
}
