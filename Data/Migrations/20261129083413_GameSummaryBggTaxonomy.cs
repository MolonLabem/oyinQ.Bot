using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class GameSummaryBggTaxonomy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string[]>(
                name: "BggCategories",
                table: "GameSummaries",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "BggMechanics",
                table: "GameSummaries",
                type: "text[]",
                nullable: true);

            migrationBuilder.AddColumn<string[]>(
                name: "BggSubdomains",
                table: "GameSummaries",
                type: "text[]",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BggCategories",
                table: "GameSummaries");

            migrationBuilder.DropColumn(
                name: "BggMechanics",
                table: "GameSummaries");

            migrationBuilder.DropColumn(
                name: "BggSubdomains",
                table: "GameSummaries");
        }
    }
}
