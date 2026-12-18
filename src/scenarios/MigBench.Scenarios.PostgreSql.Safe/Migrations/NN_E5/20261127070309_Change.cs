using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.NN_E5;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumnIfNotExistsFromModel(
            operationFactory: static operationBuilder => operationBuilder.AddColumn<int>(
            name: "Priority",
            table: "Tickets",
            type: "integer",
            nullable: false,
            defaultValue: 0),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumnIfExists(
            name: "Priority",
            table: "Tickets");
    }
}
