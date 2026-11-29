using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class TrackTelegramBotRemoval : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BotMembershipChangedAt",
                table: "KnownTelegramChats",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "BotMembershipUpdateId",
                table: "KnownTelegramChats",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "BotRemovedAt",
                table: "KnownTelegramChats",
                type: "timestamp with time zone",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BotMembershipChangedAt",
                table: "KnownTelegramChats");

            migrationBuilder.DropColumn(
                name: "BotMembershipUpdateId",
                table: "KnownTelegramChats");

            migrationBuilder.DropColumn(
                name: "BotRemovedAt",
                table: "KnownTelegramChats");
        }
    }
}
