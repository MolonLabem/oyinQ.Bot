using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class WishlistTimeProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddUniqueConstraint(
                name: "AK_GameGatherings_PublicId",
                table: "GameGatherings",
                column: "PublicId");

            migrationBuilder.CreateTable(
                name: "WishTimeProposals",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    CommunityKey = table.Column<string>(type: "character varying(32)", nullable: false),
                    HostId = table.Column<long>(type: "bigint", nullable: false),
                    BggId = table.Column<long>(type: "bigint", nullable: false),
                    SnapshotJson = table.Column<string>(type: "jsonb", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Slots = table.Column<DateTimeOffset[]>(type: "timestamp with time zone[]", nullable: false),
                    Cancelled = table.Column<bool>(type: "boolean", nullable: false),
                    GatheringId = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WishTimeProposals", x => x.Id);
                    table.ForeignKey(
                        name: "FK_WishTimeProposals_GameGatherings_GatheringId",
                        column: x => x.GatheringId,
                        principalTable: "GameGatherings",
                        principalColumn: "PublicId",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_WishTimeProposals_OyinQCommunities_CommunityKey",
                        column: x => x.CommunityKey,
                        principalTable: "OyinQCommunities",
                        principalColumn: "Key",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_WishTimeProposals_Participants_HostId",
                        column: x => x.HostId,
                        principalTable: "Participants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "WishTimeVotes",
                columns: table => new
                {
                    ProposalId = table.Column<Guid>(type: "uuid", nullable: false),
                    ParticipantId = table.Column<long>(type: "bigint", nullable: false),
                    Slot = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_WishTimeVotes", x => new { x.ProposalId, x.ParticipantId, x.Slot });
                    table.ForeignKey(
                        name: "FK_WishTimeVotes_Participants_ParticipantId",
                        column: x => x.ParticipantId,
                        principalTable: "Participants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_WishTimeVotes_WishTimeProposals_ProposalId",
                        column: x => x.ProposalId,
                        principalTable: "WishTimeProposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_WishTimeProposals_CommunityKey_BggId_CreatedAt",
                table: "WishTimeProposals",
                columns: new[] { "CommunityKey", "BggId", "CreatedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_WishTimeProposals_GatheringId",
                table: "WishTimeProposals",
                column: "GatheringId");

            migrationBuilder.CreateIndex(
                name: "IX_WishTimeProposals_HostId",
                table: "WishTimeProposals",
                column: "HostId");

            migrationBuilder.CreateIndex(
                name: "IX_WishTimeVotes_ParticipantId",
                table: "WishTimeVotes",
                column: "ParticipantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "WishTimeVotes");

            migrationBuilder.DropTable(
                name: "WishTimeProposals");

            migrationBuilder.DropUniqueConstraint(
                name: "AK_GameGatherings_PublicId",
                table: "GameGatherings");
        }
    }
}
