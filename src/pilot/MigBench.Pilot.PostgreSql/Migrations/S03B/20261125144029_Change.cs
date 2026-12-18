using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace MigBench.Pilot.PostgreSql.Migrations.S03B
{
    /// <inheritdoc />
    public partial class Change : Migration
    {
        /// <inheritdoc />
        // PILOT VARIANT, EDITED BY HAND: removed "defaultValue: 0" from Up.
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "CustomerId",
                table: "Orders",
                type: "integer",
                nullable: false,
                oldClrType: typeof(int),
                oldType: "integer",
                oldNullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<int>(
                name: "CustomerId",
                table: "Orders",
                type: "integer",
                nullable: true,
                oldClrType: typeof(int),
                oldType: "integer");
        }
    }
}
