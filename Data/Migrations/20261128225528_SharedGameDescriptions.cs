using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class SharedGameDescriptions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GameSummaries",
                columns: table => new
                {
                    BggId = table.Column<long>(type: "bigint", nullable: false),
                    Source = table.Column<int>(type: "integer", nullable: false),
                    Title = table.Column<string>(type: "text", nullable: false),
                    Description = table.Column<string>(type: "text", nullable: false),
                    SourceHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    ShortDescriptionRu = table.Column<string>(type: "text", nullable: true),
                    SummarySource = table.Column<int>(type: "integer", nullable: true),
                    GeneratedFromHash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true),
                    NextAttemptAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Attempts = table.Column<int>(type: "integer", nullable: false),
                    LeaseId = table.Column<Guid>(type: "uuid", nullable: true),
                    LeaseUntil = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameSummaries", x => x.BggId);
                });

            migrationBuilder.CreateTable(
                name: "GameSummaryDailyUsage",
                columns: table => new
                {
                    Day = table.Column<DateOnly>(type: "date", nullable: false),
                    CostUsd = table.Column<decimal>(type: "numeric(22,12)", precision: 22, scale: 12, nullable: false),
                    Requests = table.Column<int>(type: "integer", nullable: false),
                    Tokens = table.Column<long>(type: "bigint", nullable: false),
                    BlockedModels = table.Column<string[]>(type: "text[]", nullable: false),
                    RetryAfter = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GameSummaryDailyUsage", x => x.Day);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GameSummaries_NextAttemptAt",
                table: "GameSummaries",
                column: "NextAttemptAt",
                filter: "\"NextAttemptAt\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GameSummaries");

            migrationBuilder.DropTable(
                name: "GameSummaryDailyUsage");
        }
    }
}
