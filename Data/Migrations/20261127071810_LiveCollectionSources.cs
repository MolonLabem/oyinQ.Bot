using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace oyinQ.Bot.Data.Migrations
{
    /// <inheritdoc />
    public partial class LiveCollectionSources : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "BggOwnershipRevision",
                table: "Participants",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "BggSourceUsername",
                table: "ParticipantCollectionItems",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "ManualCollectionJson",
                table: "Clubs",
                type: "text",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "SourceCollectionJson",
                table: "ClubBggImports",
                type: "text",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "ClubProfileLinks",
                columns: table => new
                {
                    ClubId = table.Column<long>(type: "bigint", nullable: false),
                    ParticipantId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ClubProfileLinks", x => new { x.ClubId, x.ParticipantId });
                    table.ForeignKey(
                        name: "FK_ClubProfileLinks_Clubs_ClubId",
                        column: x => x.ClubId,
                        principalTable: "Clubs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_ClubProfileLinks_Participants_ParticipantId",
                        column: x => x.ParticipantId,
                        principalTable: "Participants",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ClubProfileLinks_ParticipantId",
                table: "ClubProfileLinks",
                column: "ParticipantId");

            migrationBuilder.Sql("""
                INSERT INTO "ClubProfileLinks" ("ClubId", "ParticipantId")
                SELECT DISTINCT i."ClubId", i."ParticipantId"
                FROM "ClubImportItems" i
                JOIN "Participants" p ON p."Id" = i."ParticipantId" AND p."DeletedAt" IS NULL
                JOIN "Clubs" c ON c."Id" = i."ClubId" AND c."SourceClubId" IS NULL
                JOIN "OyinQCommunities" b ON b."Key" = c."BotChatKey" AND b."IsActive" AND b."DeletedAt" IS NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ClubProfileLinks");

            migrationBuilder.DropColumn(
                name: "BggOwnershipRevision",
                table: "Participants");

            migrationBuilder.DropColumn(
                name: "BggSourceUsername",
                table: "ParticipantCollectionItems");

            migrationBuilder.DropColumn(
                name: "ManualCollectionJson",
                table: "Clubs");

            migrationBuilder.DropColumn(
                name: "SourceCollectionJson",
                table: "ClubBggImports");
        }
    }
}
