using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Scenarios.PostgreSql.Migrations.RN_E3
{
    /// <inheritdoc />
    public partial class Change : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "LastName",
                table: "Persons",
                newName: "GivenName");

            migrationBuilder.RenameColumn(
                name: "FirstName",
                table: "Persons",
                newName: "FamilyName");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameColumn(
                name: "GivenName",
                table: "Persons",
                newName: "LastName");

            migrationBuilder.RenameColumn(
                name: "FamilyName",
                table: "Persons",
                newName: "FirstName");
        }
    }
}
