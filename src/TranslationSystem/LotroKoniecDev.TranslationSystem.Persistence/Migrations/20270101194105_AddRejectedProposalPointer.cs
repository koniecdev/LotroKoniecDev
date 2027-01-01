using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// The first of three migrations for #1345: where a row keeps the text that was sent back last.
    /// </summary>
    /// <remarks>
    /// One table in each of the first two migrations: adding a column takes the strongest lock. A transaction of
    /// the running release that read one of the tables and then touches the other would deadlock with a migration
    /// that holds both.
    /// </remarks>
    public partial class AddRejectedProposalPointer : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "RejectedProposalId",
                schema: "translation",
                table: "Translations",
                type: "uuid",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "RejectedProposalId",
                schema: "translation",
                table: "Translations");
        }
    }
}
