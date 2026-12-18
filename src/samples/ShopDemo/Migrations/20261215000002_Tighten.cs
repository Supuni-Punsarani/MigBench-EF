using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;

namespace ShopDemo.Migrations;

// The pending migration to check: it tightens the schema, which can break or change existing data.
[DbContext(typeof(ShopContext))]
[Migration("20261215000002_Tighten")]
public class Tighten : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AlterColumn<string>(
            name: "Phone", table: "Customers", maxLength: 20, nullable: true,
            oldClrType: typeof(string), oldMaxLength: 50, oldNullable: true);

        migrationBuilder.AlterColumn<string>(
            name: "Nickname", table: "Customers", maxLength: 50, nullable: false, defaultValue: "",
            oldClrType: typeof(string), oldMaxLength: 50, oldNullable: true);

        migrationBuilder.AlterColumn<decimal>(
            name: "Total", table: "Orders", precision: 18, scale: 2, nullable: false,
            oldClrType: typeof(decimal), oldPrecision: 18, oldScale: 4);

        migrationBuilder.CreateIndex(name: "IX_Customers_Email", table: "Customers", column: "Email", unique: true);
        migrationBuilder.CreateIndex(name: "IX_Orders_CustomerId", table: "Orders", column: "CustomerId");

        migrationBuilder.AddForeignKey(
            name: "FK_Orders_Customers_CustomerId", table: "Orders", column: "CustomerId",
            principalTable: "Customers", principalColumn: "Id", onDelete: ReferentialAction.Cascade);
    }

    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropForeignKey(name: "FK_Orders_Customers_CustomerId", table: "Orders");
        migrationBuilder.DropIndex(name: "IX_Orders_CustomerId", table: "Orders");
        migrationBuilder.DropIndex(name: "IX_Customers_Email", table: "Customers");
    }

    protected override void BuildTargetModel(ModelBuilder modelBuilder) =>
        modelBuilder.HasAnnotation("ProductVersion", "10.0.15");
}
