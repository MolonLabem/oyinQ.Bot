using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class ClubImportSourcesAndProfileVisibility : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsProfileVisible",
                table: "Participants",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ShareId",
                table: "Participants",
                type: "uuid",
                nullable: false,
                defaultValueSql: "gen_random_uuid()");

            migrationBuilder.CreateTable(
                name: "ClubImportItems",
                columns: table => new
                {
                    ClubId = table.Column<long>(type: "bigint", nullable: false),
                    ParticipantId = table.Column<long>(type: "bigint", nullable: false),
                    GameBggId = table.Column<long>(type: "bigint", nullable: false),
                    ItemBggId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClubImportItems", x => new { x.ClubId, x.ParticipantId, x.GameBggId, x.ItemBggId });
                    table.ForeignKey(
                        name: "FK_ClubImportItems_Clubs_ClubId",
                        column: x => x.ClubId,
                        principalTable: "Clubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ClubImportItems_Participants_ParticipantId",
                        column: x => x.ParticipantId,
                        principalTable: "Participants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Participants_ShareId",
                table: "Participants",
                column: "ShareId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ClubImportItems_ParticipantId",
                table: "ClubImportItems",
                column: "ParticipantId");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ClubImportItems");

            migrationBuilder.DropIndex(
                name: "IX_Participants_ShareId",
                table: "Participants");

            migrationBuilder.DropColumn(
                name: "IsProfileVisible",
                table: "Participants");

            migrationBuilder.DropColumn(
                name: "ShareId",
                table: "Participants");
        }
    }
}
