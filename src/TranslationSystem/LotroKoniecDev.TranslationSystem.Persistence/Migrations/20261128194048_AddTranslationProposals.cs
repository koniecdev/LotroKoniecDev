using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// The first of three migrations for #1384 (spec 0014, ADR-0073): the empty proposal table and the
    /// four new nullable columns on <c>Translations</c>. No data changes here.
    /// </summary>
    /// <remarks>
    /// Why three migrations: EF commits each migration in its own transaction, and ADD COLUMN holds a lock
    /// that blocks every read of <c>Translations</c> until the commit. So this migration does only quick
    /// catalog work on an empty table after the ADD COLUMNs. The backfill comes in <c>BackfillTranslationProposals</c>,
    /// the pointer keys and their indexes in <c>AddTranslationProposalPointerKeys</c>; neither blocks a read.
    ///
    /// N-1 note (ADR-0023): the previous revision does not map the new table or columns, so it keeps
    /// working. Its COPY of new rows lists its columns by name, so the new columns get NULL.
    /// </remarks>
    public partial class AddTranslationProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // First: ACCESS EXCLUSIVE before any weaker lock on Translations (the new table's foreign key
            // takes one), so it never has to grow from one while a transaction of the previous revision
            // waits to write (#1384). A test pins it.
            migrationBuilder.AddColumn<Guid>(
                name: "LiveProposalId",
                schema: "translation",
                table: "Translations",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "ProposalStampAt",
                schema: "translation",
                table: "Translations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "ProposalStampNeedsReview",
                schema: "translation",
                table: "Translations",
                type: "boolean",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "WaitingProposalId",
                schema: "translation",
                table: "Translations",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "TranslationProposals",
                schema: "translation",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uuid", nullable: false),
                    TranslationId = table.Column<Guid>(type: "uuid", nullable: false),
                    AuthorId = table.Column<Guid>(type: "uuid", nullable: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    WrittenAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    Origin = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    CopiedFromProposalId = table.Column<Guid>(type: "uuid", nullable: true),
                    Outcome = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    DecidedById = table.Column<Guid>(type: "uuid", nullable: true),
                    DecidedAt = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    Text = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TranslationProposals", x => x.Id);
                    table.CheckConstraint("CK_TranslationProposals_Decision", "(\"Outcome\" = 'Waiting' AND \"DecidedAt\" IS NULL AND \"DecidedById\" IS NULL) OR (\"Outcome\" <> 'Waiting' AND \"DecidedAt\" IS NOT NULL AND (\"Outcome\" NOT IN ('Approved', 'Rejected') OR \"DecidedById\" IS NOT NULL))");
                    table.CheckConstraint("CK_TranslationProposals_Text_MaxLength", "length(\"Text\") <= 32767");
                    table.ForeignKey(
                        name: "FK_TranslationProposals_TranslationProposals_CopiedFromProposa~",
                        column: x => x.CopiedFromProposalId,
                        principalSchema: "translation",
                        principalTable: "TranslationProposals",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TranslationProposals_Translations_TranslationId",
                        column: x => x.TranslationId,
                        principalSchema: "translation",
                        principalTable: "Translations",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TranslationProposals_Translators_AuthorId",
                        column: x => x.AuthorId,
                        principalSchema: "translation",
                        principalTable: "Translators",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TranslationProposals_Translators_DecidedById",
                        column: x => x.DecidedById,
                        principalSchema: "translation",
                        principalTable: "Translators",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TranslationProposals_AuthorId",
                schema: "translation",
                table: "TranslationProposals",
                column: "AuthorId");

            migrationBuilder.CreateIndex(
                name: "IX_TranslationProposals_CopiedFromProposalId",
                schema: "translation",
                table: "TranslationProposals",
                column: "CopiedFromProposalId");

            migrationBuilder.CreateIndex(
                name: "IX_TranslationProposals_DecidedById",
                schema: "translation",
                table: "TranslationProposals",
                column: "DecidedById");

            migrationBuilder.CreateIndex(
                name: "IX_TranslationProposals_OneWaitingPerTranslation",
                schema: "translation",
                table: "TranslationProposals",
                columns: new[] { "TranslationId", "Outcome" },
                unique: true,
                filter: "\"Outcome\" = 'Waiting'");

            migrationBuilder.CreateIndex(
                name: "IX_TranslationProposals_TranslationId_CreatedAt",
                schema: "translation",
                table: "TranslationProposals",
                columns: new[] { "TranslationId", "CreatedAt" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LiveProposalId",
                schema: "translation",
                table: "Translations");

            migrationBuilder.DropColumn(
                name: "ProposalStampAt",
                schema: "translation",
                table: "Translations");

            migrationBuilder.DropColumn(
                name: "ProposalStampNeedsReview",
                schema: "translation",
                table: "Translations");

            migrationBuilder.DropColumn(
                name: "WaitingProposalId",
                schema: "translation",
                table: "Translations");

            migrationBuilder.DropTable(
                name: "TranslationProposals",
                schema: "translation");
        }
    }
}
