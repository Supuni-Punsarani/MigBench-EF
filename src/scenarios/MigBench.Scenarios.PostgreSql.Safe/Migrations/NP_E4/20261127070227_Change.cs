using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.NP_E4;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<decimal>(
            name: "Reading",
            table: "Sensors",
            type: "numeric(4,1)",
            precision: 4,
            scale: 1,
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "numeric(6,3)",
            oldPrecision: 6,
            oldScale: 3),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<decimal>(
            name: "Reading",
            table: "Sensors",
            type: "numeric(6,3)",
            precision: 6,
            scale: 3,
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "numeric(4,1)",
            oldPrecision: 4,
            oldScale: 1),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }
}
