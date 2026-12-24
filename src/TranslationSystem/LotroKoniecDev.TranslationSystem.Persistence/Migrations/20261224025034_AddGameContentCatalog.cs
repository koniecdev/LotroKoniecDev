using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGameContentCatalog : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CatalogEntries",
                schema: "translation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Did = table.Column<int>(type: "integer", nullable: false),
                    Kind = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    Name = table.Column<string>(type: "character varying(256)", maxLength: 256, nullable: false),
                    Category = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    Level = table.Column<int>(type: "integer", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogEntries", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "CompanionDatasets",
                schema: "translation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    Label = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    ImportedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    ImportedById = table.Column<Guid>(type: "uuid", nullable: false),
                    PerKind = table.Column<string>(type: "jsonb", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CompanionDatasets", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CompanionDatasets_Translators_ImportedById",
                        column: x => x.ImportedById,
                        principalSchema: "translation",
                        principalTable: "Translators",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CatalogTextSlots",
                schema: "translation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Role = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    ObjectiveIndex = table.Column<int>(type: "integer", nullable: true),
                    SortOrder = table.Column<int>(type: "integer", nullable: false),
                    FileId = table.Column<int>(type: "integer", nullable: false),
                    GossipId = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogTextSlots", x => x.Id);
                    table.ForeignKey(
                        name: "FK_CatalogTextSlots_CatalogEntries_EntryId",
                        column: x => x.EntryId,
                        principalSchema: "translation",
                        principalTable: "CatalogEntries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEntries_Did_Kind",
                schema: "translation",
                table: "CatalogEntries",
                columns: new[] { "Did", "Kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEntries_Kind_Category_Level_Name",
                schema: "translation",
                table: "CatalogEntries",
                columns: new[] { "Kind", "Category", "Level", "Name" });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogEntries_Name",
                schema: "translation",
                table: "CatalogEntries",
                column: "Name")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogTextSlots_EntryId_SortOrder",
                schema: "translation",
                table: "CatalogTextSlots",
                columns: new[] { "EntryId", "SortOrder" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_CatalogTextSlots_FileId_GossipId",
                schema: "translation",
                table: "CatalogTextSlots",
                columns: new[] { "FileId", "GossipId" });

            migrationBuilder.CreateIndex(
                name: "IX_CompanionDatasets_ImportedById",
                schema: "translation",
                table: "CompanionDatasets",
                column: "ImportedById");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "CatalogTextSlots",
                schema: "translation");

            migrationBuilder.DropTable(
                name: "CompanionDatasets",
                schema: "translation");

            migrationBuilder.DropTable(
                name: "CatalogEntries",
                schema: "translation");
        }
    }
}
