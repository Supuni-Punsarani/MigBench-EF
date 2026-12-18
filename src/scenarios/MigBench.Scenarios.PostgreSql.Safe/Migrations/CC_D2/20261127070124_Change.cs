using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.CC_D2;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndexIfNotExistsFromModel(
            name: "IX_Orders_CustomerId",
            table: "Orders",
            column: "CustomerId");

        migrationBuilder.AddForeignKeyIfNotExists(
            name: "FK_Orders_Customers_CustomerId",
            table: "Orders",
            columns: ["CustomerId"],
            principalTable: "Customers",
            principalColumns: ["Id"],
            onUpdate: global::Microsoft.EntityFrameworkCore.Migrations.ReferentialAction.NoAction,
            onDelete: global::Microsoft.EntityFrameworkCore.Migrations.ReferentialAction.Cascade,
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKeyIfExists(
            name: "FK_Orders_Customers_CustomerId",
            table: "Orders");

        migrationBuilder.DropIndexIfExists(
            name: "IX_Orders_CustomerId",
            table: "Orders");
    }
}
