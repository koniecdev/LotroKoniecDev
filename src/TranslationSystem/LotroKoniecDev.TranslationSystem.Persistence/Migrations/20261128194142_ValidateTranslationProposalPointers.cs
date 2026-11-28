using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// The third of three migrations for #1384: checks the existing rows against the two pointer keys and
    /// builds their indexes.
    /// </summary>
    /// <remarks>
    /// VALIDATE CONSTRAINT lets reads and writes go on. A plain CREATE INDEX blocks writes while it builds,
    /// never reads; CONCURRENTLY cannot run inside the idempotent script the N-1 proof applies (ADR-0024).
    /// If this migration fails, the NOT VALID keys of the one before already bind every new write, and a
    /// re-run repeats only this one.
    /// </remarks>
    public partial class ValidateTranslationProposalPointers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                ALTER TABLE translation."Translations"
                    VALIDATE CONSTRAINT "FK_Translations_TranslationProposals_LiveProposalId";

                ALTER TABLE translation."Translations"
                    VALIDATE CONSTRAINT "FK_Translations_TranslationProposals_WaitingProposalId";
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Translations_LiveProposalId",
                schema: "translation",
                table: "Translations",
                column: "LiveProposalId",
                filter: "\"LiveProposalId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Translations_WaitingProposalId",
                schema: "translation",
                table: "Translations",
                column: "WaitingProposalId",
                filter: "\"WaitingProposalId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Translations_LiveProposalId",
                schema: "translation",
                table: "Translations");

            migrationBuilder.DropIndex(
                name: "IX_Translations_WaitingProposalId",
                schema: "translation",
                table: "Translations");
        }
    }
}
