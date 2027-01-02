using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace RestauranteApp.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IngredientesSinContar : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "is_tracked",
                table: "inventory_items",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "is_tracked",
                table: "inventory_items");
        }
    }
}
