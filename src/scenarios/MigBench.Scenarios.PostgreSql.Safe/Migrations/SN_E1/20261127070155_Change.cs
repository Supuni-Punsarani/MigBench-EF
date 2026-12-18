using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.SN_E1;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<string>(
            name: "Code",
            table: "Codes",
            type: "character varying(10)",
            unicode: false,
            maxLength: 10,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "character varying(100)",
            oldUnicode: false,
            oldMaxLength: 100,
            oldNullable: true),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<string>(
            name: "Code",
            table: "Codes",
            type: "character varying(100)",
            unicode: false,
            maxLength: 100,
            nullable: true,
            oldClrType: typeof(string),
            oldType: "character varying(10)",
            oldUnicode: false,
            oldMaxLength: 10,
            oldNullable: true),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }
}
