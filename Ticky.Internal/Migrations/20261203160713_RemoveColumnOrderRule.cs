using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ticky.Internal.Migrations
{
    /// <inheritdoc />
    public partial class RemoveColumnOrderRule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Columns on an instance that never ran 1.11 or later still have only their old ordering rule (-1 means it
            // was converted to a card placement already). Convert them here as startup did, since the rule goes.
            // Due date (1), priority (3) and newest first (5) put new cards on top; the others at the bottom.
            migrationBuilder.Sql(
                "UPDATE `Columns` SET `NewCardPlacement` = CASE WHEN `OrderRule` IN (1, 3, 5) THEN 0 ELSE 1 END WHERE `OrderRule` <> -1;");

            migrationBuilder.DropColumn(
                name: "OrderRule",
                table: "Columns");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "OrderRule",
                table: "Columns",
                type: "int",
                nullable: false,
                // Marked converted, so an older Ticky doesn't reset each column's card placement on startup.
                defaultValue: -1);
        }
    }
}
