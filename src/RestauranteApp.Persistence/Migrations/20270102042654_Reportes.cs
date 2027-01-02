using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RestauranteApp.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Reportes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_waste",
                table: "stock_movements",
                columns: new[] { "tenant_id", "created_at" },
                filter: "kind = 'Merma'");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_stock_movements_waste",
                table: "stock_movements");
        }
    }
}
