using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class MultiCommunityForumGroups : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_TelegramChatId_ManagedMessageThreadId",
                table: "OyinQCommunities");

            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_TelegramChatId_Mode",
                table: "OyinQCommunities");

            migrationBuilder.AddColumn<bool>(
                name: "IsNameManuallyConfirmed",
                table: "TelegramForumTopics",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<int>(
                name: "LastNameMessageId",
                table: "TelegramForumTopics",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "TopicReleasedAt",
                table: "OyinQCommunities",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "UsesSharedCollection",
                table: "Clubs",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "TelegramForumTopicCreations",
                columns: table => new
                {
                    TelegramChatId = table.Column<long>(type: "bigint", nullable: false),
                    RequestedName = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    RequestedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TelegramForumTopicCreations", x => new { x.TelegramChatId, x.RequestedName });
                });

            migrationBuilder.CreateIndex(
                name: "IX_OyinQCommunities_ChatWide",
                table: "OyinQCommunities",
                column: "TelegramChatId",
                unique: true,
                filter: "\"DeletedAt\" IS NULL AND \"TopicReleasedAt\" IS NULL AND \"ManagedMessageThreadId\" IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OyinQCommunities_OneClubPerChat",
                table: "OyinQCommunities",
                column: "TelegramChatId",
                unique: true,
                filter: "\"DeletedAt\" IS NULL AND \"Mode\" = 0");

            migrationBuilder.CreateIndex(
                name: "IX_OyinQCommunities_TelegramChatId_ManagedMessageThreadId",
                table: "OyinQCommunities",
                columns: new[] { "TelegramChatId", "ManagedMessageThreadId" },
                unique: true,
                filter: "\"DeletedAt\" IS NULL AND \"TopicReleasedAt\" IS NULL AND \"ManagedMessageThreadId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "TelegramForumTopicCreations");

            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_ChatWide",
                table: "OyinQCommunities");

            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_OneClubPerChat",
                table: "OyinQCommunities");

            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_TelegramChatId_ManagedMessageThreadId",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "IsNameManuallyConfirmed",
                table: "TelegramForumTopics");

            migrationBuilder.DropColumn(
                name: "LastNameMessageId",
                table: "TelegramForumTopics");

            migrationBuilder.DropColumn(
                name: "TopicReleasedAt",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "UsesSharedCollection",
                table: "Clubs");

            migrationBuilder.CreateIndex(
                name: "IX_OyinQCommunities_TelegramChatId_ManagedMessageThreadId",
                table: "OyinQCommunities",
                columns: new[] { "TelegramChatId", "ManagedMessageThreadId" },
                unique: true,
                filter: "\"DeletedAt\" IS NULL AND \"ManagedMessageThreadId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OyinQCommunities_TelegramChatId_Mode",
                table: "OyinQCommunities",
                columns: new[] { "TelegramChatId", "Mode" },
                unique: true,
                filter: "\"DeletedAt\" IS NULL");
        }
    }
}
