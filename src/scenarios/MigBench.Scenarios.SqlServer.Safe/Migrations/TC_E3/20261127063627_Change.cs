using System;
using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.SqlServer.Safe.Migrations.TC_E3;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<DateOnly>(
            name: "HeldOn",
            table: "Meetings",
            type: "date",
            nullable: false,
            oldClrType: typeof(DateTime),
            oldType: "datetime2"),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumnIfDifferentFromModel(
            operationFactory: static operationBuilder => operationBuilder.AlterColumn<DateTime>(
            name: "HeldOn",
            table: "Meetings",
            type: "datetime2",
            nullable: false,
            oldClrType: typeof(DateOnly),
            oldType: "date"),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }
}
