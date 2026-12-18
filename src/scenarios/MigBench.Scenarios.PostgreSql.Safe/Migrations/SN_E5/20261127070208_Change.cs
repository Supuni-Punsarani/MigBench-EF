using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.SN_E5;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<string>(
            name: "Sku",
            table: "Products",
            type: "character varying(40)",
            maxLength: 40,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(100)",
            oldMaxLength: 100),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<string>(
            name: "Sku",
            table: "Products",
            type: "character varying(100)",
            maxLength: 100,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "character varying(40)",
            oldMaxLength: 40),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }
}
