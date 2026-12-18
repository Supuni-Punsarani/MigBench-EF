using Doka.EntityFrameworkCore.SafeMigrations;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Safe.Migrations.CC_E5;

/// <inheritdoc />
public partial class Change : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndexIfNotExistsFromModel(
            name: "IX_Books_AuthorId",
            table: "Books",
            column: "AuthorId");

        migrationBuilder.AddForeignKeyIfNotExists(
            name: "FK_Books_Authors_AuthorId",
            table: "Books",
            columns: ["AuthorId"],
            principalTable: "Authors",
            principalColumns: ["Id"],
            onUpdate: global::Microsoft.EntityFrameworkCore.Migrations.ReferentialAction.NoAction,
            onDelete: global::Microsoft.EntityFrameworkCore.Migrations.ReferentialAction.NoAction,
            policy: global::Doka.EntityFrameworkCore.SafeMigrations.SafeMigrationPolicy.ThrowIfDifferent);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKeyIfExists(
            name: "FK_Books_Authors_AuthorId",
            table: "Books");

        migrationBuilder.DropIndexIfExists(
            name: "IX_Books_AuthorId",
            table: "Books");
    }
}
