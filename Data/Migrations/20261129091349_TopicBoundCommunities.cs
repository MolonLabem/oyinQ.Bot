using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class TopicBoundCommunities : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_TelegramChatId",
                table: "OyinQCommunities");

            migrationBuilder.AddColumn<int>(
                name: "ManagedMessageThreadId",
                table: "OyinQCommunities",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "LastLifecycleMessageId",
                table: "TelegramForumTopics",
                type: "integer",
                nullable: true);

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

            migrationBuilder.AddCheckConstraint(
                name: "CK_OyinQCommunities_ManagedMessageThreadId",
                table: "OyinQCommunities",
                sql: "\"ManagedMessageThreadId\" IS NULL OR \"ManagedMessageThreadId\" > 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_TelegramChatId_ManagedMessageThreadId",
                table: "OyinQCommunities");

            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_TelegramChatId_Mode",
                table: "OyinQCommunities");

            migrationBuilder.DropCheckConstraint(
                name: "CK_OyinQCommunities_ManagedMessageThreadId",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "ManagedMessageThreadId",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "LastLifecycleMessageId",
                table: "TelegramForumTopics");

            migrationBuilder.CreateIndex(
                name: "IX_OyinQCommunities_TelegramChatId",
                table: "OyinQCommunities",
                column: "TelegramChatId",
                unique: true,
                filter: "\"DeletedAt\" IS NULL");
        }
    }
}
