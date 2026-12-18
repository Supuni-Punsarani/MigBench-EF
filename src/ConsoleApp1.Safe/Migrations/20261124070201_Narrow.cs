using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ConsoleApp1.Safe.Migrations;

/// <inheritdoc />
public partial class Narrow : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<string>(
            name: "Name",
            table: "Customers",
            type: "nvarchar(50)",
            maxLength: 50,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(200)",
            oldMaxLength: 200),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<string>(
            name: "Name",
            table: "Customers",
            type: "nvarchar(200)",
            maxLength: 200,
            nullable: false,
            oldClrType: typeof(string),
            oldType: "nvarchar(50)",
            oldMaxLength: 50),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }
}
