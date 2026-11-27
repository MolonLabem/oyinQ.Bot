using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class CommunityRecruitmentAndWishTimeVoting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RecruitmentDigests_CommunityKey",
                table: "RecruitmentDigests");

            migrationBuilder.AddColumn<string>(
                name: "Comment",
                table: "WishTimeProposals",
                type: "character varying(240)",
                maxLength: 240,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MinimumPlayers",
                table: "WishTimeProposals",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextSlotExpiryAt",
                table: "WishTimeProposals",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "PublicationAttemptId",
                table: "WishTimeProposals",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "PublicationLeaseExpiresAt",
                table: "WishTimeProposals",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "PublicationRevision",
                table: "WishTimeProposals",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "PublicationStatus",
                table: "WishTimeProposals",
                type: "integer",
                nullable: false,
                defaultValue: 6);

            migrationBuilder.AddColumn<long>(
                name: "TelegramChatId",
                table: "WishTimeProposals",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "TelegramMessageId",
                table: "WishTimeProposals",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Error",
                table: "RecruitmentDigests",
                type: "character varying(250)",
                maxLength: 250,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ExplicitAnnouncement",
                table: "RecruitmentDigests",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "GatheringId",
                table: "RecruitmentDigests",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoRecruitmentEnabled",
                table: "OyinQCommunities",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<int>(
                name: "AutoRecruitmentLeadHours",
                table: "OyinQCommunities",
                type: "integer",
                nullable: false,
                defaultValue: 12);

            migrationBuilder.AddColumn<int>(
                name: "RecruitmentTopicOverride",
                table: "OyinQCommunities",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ProposalId",
                table: "Notifications",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ProposalSlot",
                table: "Notifications",
                type: "integer",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "WishTimeCallbacks",
                columns: table => new
                {
                    CallbackId = table.Column<string>(type: "character varying(128)", maxLength: 128, nullable: false),
                    ProposalId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParticipantId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WishTimeCallbacks", x => x.CallbackId);
                    table.ForeignKey(
                        name: "FK_WishTimeCallbacks_Participants_ParticipantId",
                        column: x => x.ParticipantId,
                        principalTable: "Participants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_WishTimeCallbacks_WishTimeProposals_ProposalId",
                        column: x => x.ProposalId,
                        principalTable: "WishTimeProposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WishTimeProposals_PublicationStatus_NextSlotExpiryAt",
                table: "WishTimeProposals",
                columns: new[] { "PublicationStatus", "NextSlotExpiryAt" });

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentDigests_CommunityKey",
                table: "RecruitmentDigests",
                column: "CommunityKey",
                unique: true,
                filter: "\"State\" IN (0, 1, 2) AND (\"GatheringId\" IS NULL OR \"ExplicitAnnouncement\")");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentDigests_GatheringId",
                table: "RecruitmentDigests",
                column: "GatheringId",
                unique: true,
                filter: "\"GatheringId\" IS NOT NULL AND NOT \"ExplicitAnnouncement\"");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Community_AutoRecruitmentLead",
                table: "OyinQCommunities",
                sql: "\"AutoRecruitmentLeadHours\" BETWEEN 1 AND 168");

            migrationBuilder.CreateIndex(
                name: "IX_WishTimeCallbacks_ParticipantId",
                table: "WishTimeCallbacks",
                column: "ParticipantId");

            migrationBuilder.CreateIndex(
                name: "IX_WishTimeCallbacks_ProposalId",
                table: "WishTimeCallbacks",
                column: "ProposalId");

            migrationBuilder.AddForeignKey(
                name: "FK_RecruitmentDigests_GameGatherings_GatheringId",
                table: "RecruitmentDigests",
                column: "GatheringId",
                principalTable: "GameGatherings",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_RecruitmentDigests_GameGatherings_GatheringId",
                table: "RecruitmentDigests");

            migrationBuilder.DropTable(
                name: "WishTimeCallbacks");

            migrationBuilder.DropIndex(
                name: "IX_WishTimeProposals_PublicationStatus_NextSlotExpiryAt",
                table: "WishTimeProposals");

            migrationBuilder.DropIndex(
                name: "IX_RecruitmentDigests_CommunityKey",
                table: "RecruitmentDigests");

            migrationBuilder.DropIndex(
                name: "IX_RecruitmentDigests_GatheringId",
                table: "RecruitmentDigests");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Community_AutoRecruitmentLead",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "Comment",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "MinimumPlayers",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "NextSlotExpiryAt",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "PublicationAttemptId",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "PublicationLeaseExpiresAt",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "PublicationRevision",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "PublicationStatus",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "TelegramChatId",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "TelegramMessageId",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "Error",
                table: "RecruitmentDigests");

            migrationBuilder.DropColumn(
                name: "ExplicitAnnouncement",
                table: "RecruitmentDigests");

            migrationBuilder.DropColumn(
                name: "GatheringId",
                table: "RecruitmentDigests");

            migrationBuilder.DropColumn(
                name: "AutoRecruitmentEnabled",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "AutoRecruitmentLeadHours",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "RecruitmentTopicOverride",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "ProposalId",
                table: "Notifications");

            migrationBuilder.DropColumn(
                name: "ProposalSlot",
                table: "Notifications");

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentDigests_CommunityKey",
                table: "RecruitmentDigests",
                column: "CommunityKey",
                unique: true,
                filter: "\"State\" IN (0, 1, 2)");
        }
    }
}
