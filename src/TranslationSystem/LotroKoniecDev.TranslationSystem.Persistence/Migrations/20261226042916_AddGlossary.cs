using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddGlossary : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "GlossaryChanges",
                schema: "translation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    EntryId = table.Column<Guid>(type: "uuid", nullable: false),
                    Kind = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    ChangedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    AfterWarnsWhenMissing = table.Column<bool>(type: "boolean", nullable: true),
                    AfterEnglishTerm = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    AfterNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    AfterOtherPolishForms = table.Column<string>(type: "character varying(2019)", maxLength: 2019, nullable: true),
                    AfterPolishTerm = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BeforeWarnsWhenMissing = table.Column<bool>(type: "boolean", nullable: true),
                    BeforeEnglishTerm = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true),
                    BeforeNote = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    BeforeOtherPolishForms = table.Column<string>(type: "character varying(2019)", maxLength: 2019, nullable: true),
                    BeforePolishTerm = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GlossaryChanges", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GlossaryChanges_Translators_AuthorId",
                        column: x => x.AuthorId,
                        principalSchema: "translation",
                        principalTable: "Translators",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "GlossaryEntries",
                schema: "translation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    PolishTerm = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    WarnsWhenMissing = table.Column<bool>(type: "boolean", nullable: false),
                    MatchText = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    IsRemoved = table.Column<bool>(type: "boolean", nullable: false),
                    LatestChangeId = table.Column<Guid>(type: "uuid", nullable: false),
                    xmin = table.Column<uint>(type: "xid", rowVersion: true, nullable: false),
                    EnglishTerm = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    Note = table.Column<string>(type: "character varying(500)", maxLength: 500, nullable: true),
                    OtherPolishForms = table.Column<string>(type: "character varying(2019)", maxLength: 2019, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_GlossaryEntries", x => x.Id);
                    table.ForeignKey(
                        name: "FK_GlossaryEntries_GlossaryChanges_LatestChangeId",
                        column: x => x.LatestChangeId,
                        principalSchema: "translation",
                        principalTable: "GlossaryChanges",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_GlossaryChanges_AuthorId",
                schema: "translation",
                table: "GlossaryChanges",
                column: "AuthorId");

            migrationBuilder.CreateIndex(
                name: "IX_GlossaryChanges_ChangedAt",
                schema: "translation",
                table: "GlossaryChanges",
                column: "ChangedAt");

            migrationBuilder.CreateIndex(
                name: "IX_GlossaryChanges_EntryId_ChangedAt",
                schema: "translation",
                table: "GlossaryChanges",
                columns: new[] { "EntryId", "ChangedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_GlossaryEntries_LatestChangeId",
                schema: "translation",
                table: "GlossaryEntries",
                column: "LatestChangeId");

            migrationBuilder.CreateIndex(
                name: "IX_GlossaryEntries_OneEntryPerPair",
                schema: "translation",
                table: "GlossaryEntries",
                columns: new[] { "MatchText", "PolishTerm" },
                unique: true,
                filter: "NOT \"IsRemoved\"");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "GlossaryEntries",
                schema: "translation");

            migrationBuilder.DropTable(
                name: "GlossaryChanges",
                schema: "translation");
        }
    }
}
