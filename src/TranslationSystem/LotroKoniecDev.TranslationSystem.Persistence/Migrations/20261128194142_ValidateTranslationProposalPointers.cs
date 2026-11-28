using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// The third of three migrations for #1384: adds the two pointer keys, checks the existing rows against
    /// them and builds their indexes.
    /// </summary>
    /// <remarks>
    /// It holds no row lock, so its table locks cannot deadlock with a save of the previous revision, which
    /// only waits until they end. The keys come NOT VALID first and VALIDATE checks the rows after. Together
    /// with the two plain CREATE INDEX they block writes for about 0.2 s on prod's size and never block
    /// reads; CONCURRENTLY cannot run inside the idempotent script the N-1 proof applies (ADR-0024). The
    /// previous revision never writes the pointer columns, so nothing is unchecked before this runs.
    /// </remarks>
    public partial class ValidateTranslationProposalPointers : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // The keys TranslationConfiguration declares.
            migrationBuilder.Sql(
                """
                ALTER TABLE translation."Translations"
                    ADD CONSTRAINT "FK_Translations_TranslationProposals_LiveProposalId"
                    FOREIGN KEY ("LiveProposalId") REFERENCES translation."TranslationProposals" ("Id")
                    ON DELETE RESTRICT NOT VALID;

                ALTER TABLE translation."Translations"
                    ADD CONSTRAINT "FK_Translations_TranslationProposals_WaitingProposalId"
                    FOREIGN KEY ("WaitingProposalId") REFERENCES translation."TranslationProposals" ("Id")
                    ON DELETE RESTRICT NOT VALID;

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

            migrationBuilder.DropForeignKey(
                name: "FK_Translations_TranslationProposals_LiveProposalId",
                schema: "translation",
                table: "Translations");

            migrationBuilder.DropForeignKey(
                name: "FK_Translations_TranslationProposals_WaitingProposalId",
                schema: "translation",
                table: "Translations");
        }
    }
}
