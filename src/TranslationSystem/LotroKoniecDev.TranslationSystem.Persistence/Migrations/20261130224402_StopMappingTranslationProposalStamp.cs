using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// No schema change: the model no longer maps the two proposal stamp columns of
    /// <c>Translations</c> (#1497), and this migration only moves the model snapshot. The columns stay,
    /// because the previous release still maps them (ADR-0023 §3); a later release drops them.
    /// </summary>
    public partial class StopMappingTranslationProposalStamp : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
        }
    }
}
