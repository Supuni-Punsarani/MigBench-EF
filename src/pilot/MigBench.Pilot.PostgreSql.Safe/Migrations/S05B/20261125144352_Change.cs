using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Pilot.PostgreSql.Safe.Migrations.S05B;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
        // PILOT VARIANT, EDITED BY HAND: DropColumn + AddColumn instead of the scaffolded rename.
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumnIfExists(
            name: "FullName",
            table: "Products");

        migrationBuilder.AddColumnIfNotExistsFromModel(
            operationFactory: static operationBuilder => operationBuilder.AddColumn<string>(
            name: "Name",
            table: "Products",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumnIfExists(
            name: "Name",
            table: "Products");

        migrationBuilder.AddColumnIfNotExistsFromModel(
            operationFactory: static operationBuilder => operationBuilder.AddColumn<string>(
            name: "FullName",
            table: "Products",
            type: "character varying(100)",
            maxLength: 100,
            nullable: true),
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.RepairIfSafe);
    }
}
