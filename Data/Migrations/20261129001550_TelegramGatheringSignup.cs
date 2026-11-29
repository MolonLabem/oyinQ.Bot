using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class TelegramGatheringSignup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<Guid>(
                name: "ProposalId",
                table: "WishTimeCallbacks",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<long>(
                name: "GatheringId",
                table: "WishTimeCallbacks",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TelegramInlineMessageId",
                table: "GameGatherings",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_WishTimeCallbacks_GatheringId",
                table: "WishTimeCallbacks",
                column: "GatheringId");

            migrationBuilder.AddCheckConstraint(
                name: "CK_TelegramCallback_Target",
                table: "WishTimeCallbacks",
                sql: "num_nonnulls(\"ProposalId\", \"GatheringId\") = 1");

            migrationBuilder.AddForeignKey(
                name: "FK_WishTimeCallbacks_GameGatherings_GatheringId",
                table: "WishTimeCallbacks",
                column: "GatheringId",
                principalTable: "GameGatherings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // Refresh only confirmed original posts. Keep ownership of any live publication attempt.
            migrationBuilder.Sql("""
                UPDATE "GameGatherings" AS g
                SET "PublicationRevision" = "PublicationRevision" + 1,
                    "PublicationStatus" = CASE WHEN "PublicationStatus" = 1 THEN 0 ELSE "PublicationStatus" END
                WHERE "TelegramChatId" IS NOT NULL AND "TelegramMessageId" IS NOT NULL
                  AND "StartsAtUtc" > CURRENT_TIMESTAMP AND "Status" IN (0, 1, 2)
                  AND "PublicationStatus" IN (0, 1, 3, 4)
                  AND EXISTS (SELECT 1 FROM "OyinQCommunities" c WHERE c."Key" = g."CommunityKey"
                              AND c."IsActive" AND c."DeletedAt" IS NULL);
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // Only proposal receipts can be represented by the previous schema.
            migrationBuilder.Sql("""DELETE FROM "WishTimeCallbacks" WHERE "GatheringId" IS NOT NULL""");
            migrationBuilder.DropForeignKey(
                name: "FK_WishTimeCallbacks_GameGatherings_GatheringId",
                table: "WishTimeCallbacks");

            migrationBuilder.DropIndex(
                name: "IX_WishTimeCallbacks_GatheringId",
                table: "WishTimeCallbacks");

            migrationBuilder.DropCheckConstraint(
                name: "CK_TelegramCallback_Target",
                table: "WishTimeCallbacks");

            migrationBuilder.DropColumn(
                name: "GatheringId",
                table: "WishTimeCallbacks");

            migrationBuilder.DropColumn(
                name: "TelegramInlineMessageId",
                table: "GameGatherings");

            migrationBuilder.AlterColumn<Guid>(
                name: "ProposalId",
                table: "WishTimeCallbacks",
                type: "uuid",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"),
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);
        }
    }
}
