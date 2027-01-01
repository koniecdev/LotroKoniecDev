using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// The second of three migrations for #1345: the reason, set exactly on a rejected proposal.
    /// </summary>
    public partial class AddProposalRejectionReason : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                schema: "translation",
                table: "TranslationProposals",
                type: "character varying(1000)",
                maxLength: 1000,
                nullable: true);

            // MIGRATION-SAFETY: acknowledged — no release before this one writes the outcome Rejected, so every
            // row that is there, and every row the running release still writes, passes the new check.
            migrationBuilder.AddCheckConstraint(
                name: "CK_TranslationProposals_RejectionReason",
                schema: "translation",
                table: "TranslationProposals",
                sql: "(\"Outcome\" = 'Rejected') = (\"RejectionReason\" IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "CK_TranslationProposals_RejectionReason",
                schema: "translation",
                table: "TranslationProposals");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                schema: "translation",
                table: "TranslationProposals");
        }
    }
}
