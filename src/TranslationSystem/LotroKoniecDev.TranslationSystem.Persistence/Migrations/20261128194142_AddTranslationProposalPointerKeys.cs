using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// The third of three migrations for #1384: adds the two pointer keys and builds their indexes.
    /// </summary>
    /// <remarks>
    /// It holds no row lock, so its table locks cannot deadlock with a save of the previous revision, which
    /// only waits until they end: about 0.2 s on prod's size, and reads never wait. CONCURRENTLY cannot run
    /// inside the idempotent script the N-1 proof applies (ADR-0024). The previous revision never writes the
    /// pointer columns, so nothing goes unchecked before this runs.
    /// </remarks>
    public partial class AddTranslationProposalPointerKeys : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // MIGRATION-SAFETY: acknowledged — every live database already has this step, and a new database
            // runs it on empty tables.
            migrationBuilder.AddForeignKey(
                name: "FK_Translations_TranslationProposals_LiveProposalId",
                schema: "translation",
                table: "Translations",
                column: "LiveProposalId",
                principalSchema: "translation",
                principalTable: "TranslationProposals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Translations_TranslationProposals_WaitingProposalId",
                schema: "translation",
                table: "Translations",
                column: "WaitingProposalId",
                principalSchema: "translation",
                principalTable: "TranslationProposals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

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
            migrationBuilder.DropForeignKey(
                name: "FK_Translations_TranslationProposals_LiveProposalId",
                schema: "translation",
                table: "Translations");

            migrationBuilder.DropForeignKey(
                name: "FK_Translations_TranslationProposals_WaitingProposalId",
                schema: "translation",
                table: "Translations");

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
