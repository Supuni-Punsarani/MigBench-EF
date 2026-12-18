using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.SqlServer.Safe.Migrations.SN_E3;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<string>(
            name: "Label",
            table: "Tags",
            type: "nvarchar(49)",
            maxLength: 49,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(50)",
            oldMaxLength: 50),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<string>(
            name: "Label",
            table: "Tags",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(49)",
            oldMaxLength: 49),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }
}
