using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class WeeklyDigestsAndVotingRoster : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "VotedAt",
                table: "WishTimeVotes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "AutoEnrollVoters",
                table: "WishTimeProposals",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateOnly>(
                name: "WeekendStart",
                table: "RecruitmentDigests",
                type: "date",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "NextWeeklyDigestAt",
                table: "OyinQCommunities",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "WeeklyDigestDay",
                table: "OyinQCommunities",
                type: "integer",
                nullable: false,
                defaultValue: 5);

            migrationBuilder.AddColumn<int>(
                name: "WeeklyDigestMinute",
                table: "OyinQCommunities",
                type: "integer",
                nullable: false,
                defaultValue: 1080);

            migrationBuilder.CreateIndex(
                name: "IX_RecruitmentDigests_CommunityKey_WeekendStart",
                table: "RecruitmentDigests",
                columns: new[] { "CommunityKey", "WeekendStart" },
                unique: true,
                filter: "\"WeekendStart\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_OyinQCommunities_NextWeeklyDigestAt",
                table: "OyinQCommunities",
                column: "NextWeeklyDigestAt",
                filter: "\"NextWeeklyDigestAt\" IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "CK_Community_WeeklyDigestSchedule",
                table: "OyinQCommunities",
                sql: "\"WeeklyDigestDay\" BETWEEN 0 AND 6 AND \"WeeklyDigestMinute\" BETWEEN 0 AND 1439");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_RecruitmentDigests_CommunityKey_WeekendStart",
                table: "RecruitmentDigests");

            migrationBuilder.DropIndex(
                name: "IX_OyinQCommunities_NextWeeklyDigestAt",
                table: "OyinQCommunities");

            migrationBuilder.DropCheckConstraint(
                name: "CK_Community_WeeklyDigestSchedule",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "VotedAt",
                table: "WishTimeVotes");

            migrationBuilder.DropColumn(
                name: "AutoEnrollVoters",
                table: "WishTimeProposals");

            migrationBuilder.DropColumn(
                name: "WeekendStart",
                table: "RecruitmentDigests");

            migrationBuilder.DropColumn(
                name: "NextWeeklyDigestAt",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "WeeklyDigestDay",
                table: "OyinQCommunities");

            migrationBuilder.DropColumn(
                name: "WeeklyDigestMinute",
                table: "OyinQCommunities");
        }
    }
}
