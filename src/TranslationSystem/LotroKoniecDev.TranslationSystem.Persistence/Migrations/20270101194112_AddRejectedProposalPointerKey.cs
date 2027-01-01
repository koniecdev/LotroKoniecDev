using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// The third of three migrations for #1345: the key of the pointer and its index.
    /// </summary>
    /// <remarks>
    /// The key locks both tables, and every save, approve and reject writes the proposals first and the row
    /// second. So this migration takes the proposals first too: the other order deadlocks with a save.
    /// </remarks>
    public partial class AddRejectedProposalPointerKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // MIGRATION-SAFETY: acknowledged — the lock ends with this short migration and stops no read. The
            // previous release never writes the pointer, so every value it holds passes the new key.
            migrationBuilder.Sql(
                """
                LOCK TABLE translation."TranslationProposals" IN SHARE ROW EXCLUSIVE MODE;
                """);

            migrationBuilder.AddForeignKey(
                name: "FK_Translations_TranslationProposals_RejectedProposalId",
                schema: "translation",
                table: "Translations",
                column: "RejectedProposalId",
                principalSchema: "translation",
                principalTable: "TranslationProposals",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.CreateIndex(
                name: "IX_Translations_RejectedProposalId",
                schema: "translation",
                table: "Translations",
                column: "RejectedProposalId",
                filter: "\"RejectedProposalId\" IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Translations_TranslationProposals_RejectedProposalId",
                schema: "translation",
                table: "Translations");

            migrationBuilder.DropIndex(
                name: "IX_Translations_RejectedProposalId",
                schema: "translation",
                table: "Translations");
        }
    }
}
