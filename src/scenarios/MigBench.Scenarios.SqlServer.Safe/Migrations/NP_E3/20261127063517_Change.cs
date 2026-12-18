using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.SqlServer.Safe.Migrations.NP_E3;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<decimal>(
            name: "Amount",
            table: "Ledger",
            type: "decimal(9,2)",
            precision: 9,
            scale: 2,
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(18,6)",
            oldPrecision: 18,
            oldScale: 6),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<decimal>(
            name: "Amount",
            table: "Ledger",
            type: "decimal(18,6)",
            precision: 18,
            scale: 6,
            nullable: false,
            oldClrType: typeof(decimal),
            oldType: "decimal(9,2)",
            oldPrecision: 9,
            oldScale: 2),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }
}
