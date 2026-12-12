using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Ticky.Internal.Migrations
{
    /// <inheritdoc />
    public partial class UniqueEmails : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "EmailIndex",
                table: "AspNetUsers");

            // An address several accounts share stays with the one that signs in with it, or else the oldest. The
            // others lose it and keep signing in with their user name, an old address that drifted from it.
            migrationBuilder.Sql(
                """
                UPDATE `AspNetUsers` u
                JOIN (
                    SELECT `NormalizedEmail`,
                        COALESCE(MIN(CASE WHEN `NormalizedUserName` = `NormalizedEmail` THEN `Id` END), MIN(`Id`)) AS `KeepId`
                    FROM `AspNetUsers`
                    WHERE `NormalizedEmail` IS NOT NULL
                    GROUP BY `NormalizedEmail`
                    HAVING COUNT(*) > 1
                ) d ON u.`NormalizedEmail` = d.`NormalizedEmail` AND u.`Id` <> d.`KeepId`
                SET u.`Email` = NULL, u.`NormalizedEmail` = NULL;
                """);

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                table: "AspNetUsers",
                column: "NormalizedEmail",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "EmailIndex",
                table: "AspNetUsers");

            migrationBuilder.CreateIndex(
                name: "EmailIndex",
                table: "AspNetUsers",
                column: "NormalizedEmail");
        }
    }
}
