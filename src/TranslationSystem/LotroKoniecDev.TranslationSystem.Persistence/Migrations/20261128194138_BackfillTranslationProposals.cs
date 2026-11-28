using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LotroKoniecDev.TranslationSystem.Persistence.Migrations
{
    /// <summary>
    /// The second of three migrations for #1384: every row with Polish gets its text as its first proposal,
    /// with the origin "backfill" (spec 0014, "Backfill"), and the row points at it. The pointer keys are
    /// added at the end, NOT VALID, so they bind new writes at once and the full check waits for
    /// <c>ValidateTranslationProposalPointers</c>.
    /// </summary>
    /// <remarks>
    /// MIGRATION-SAFETY: acknowledged. It rewrites data: it runs #1476's cleaning again and fills the new
    /// columns. Down() cannot undo the cleaning, which removes only breaks nobody meant to keep. Status,
    /// text, authors and <c>UpdatedAt</c> stay, so <c>polish.txt</c> stays byte-identical apart from the
    /// rows the cleaning changes.
    ///
    /// Mapping: an <c>Approved</c> row's text becomes an approved proposal and the live text; a
    /// <c>Draft</c> or <c>NeedsReview</c> row's text becomes the waiting proposal, because an edit after an
    /// approval keeps the approver, so today's data cannot tell whether that text was ever approved.
    /// Removed rows are included: a skipped one would stay frozen.
    ///
    /// The insert and the pointer update read one snapshot (one statement), so a row the previous revision
    /// writes meanwhile keeps the old <c>UpdatedAt</c> as its stamp and stays out of step until #1388 (spec
    /// 0014, "The deploy window"). Only row locks are taken, so no read waits.
    ///
    /// N-1 note (ADR-0023): after this migration nobody runs #1476's cleaning by hand again: it would change
    /// <c>TranslatedText</c> without its proposal and without <c>UpdatedAt</c>.
    /// </remarks>
    public partial class BackfillTranslationProposals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // #1476's cleaning, unchanged (20261121134041). It is safe to run twice, and it catches rows the
            // previous revision saved before the release with #1476 reached prod.
            migrationBuilder.Sql(
                """
                UPDATE translation."Translations"
                SET "TranslatedText" = rtrim("TranslatedText", CHR(13) || CHR(10))
                WHERE right("TranslatedText", 1) IN (CHR(13), CHR(10))
                  AND right("SourceText", 1) NOT IN (CHR(13), CHR(10))
                  AND "TranslatedText" !~ '^[[:space:]]*$';
                """);

            // A proposal needs an author, an approved one a decider, and a text that is not blank. The
            // migration fails rather than invent them (spec 0014, "Backfill"). The backfill below reads its own
            // snapshot, but the previous revision never writes such a row, and the table's NOT NULL and CHECK
            // constraints refuse one anyway.
            migrationBuilder.Sql(
                """
                DO $guard$
                DECLARE
                    no_author bigint;
                    no_approver bigint;
                    other_status bigint;
                    blank_text bigint;
                BEGIN
                    SELECT
                        count(*) FILTER (WHERE "SubmittedById" IS NULL),
                        count(*) FILTER (WHERE "Status" = 'Approved' AND "ApprovedById" IS NULL),
                        count(*) FILTER (WHERE "Status" NOT IN ('Draft', 'Approved', 'NeedsReview')),
                        count(*) FILTER (WHERE "TranslatedText" ~ '^[[:space:]]*$')
                    INTO no_author, no_approver, other_status, blank_text
                    FROM translation."Translations"
                    WHERE "TranslatedText" IS NOT NULL;

                    IF no_author + no_approver + other_status + blank_text > 0 THEN
                        RAISE EXCEPTION 'Proposal backfill (#1384) stopped. Rows with Polish and no author: %. Approved rows with no approver: %. Rows with Polish and another status: %. Rows whose Polish is only whitespace: %.',
                            no_author, no_approver, other_status, blank_text;
                    END IF;
                END
                $guard$;
                """);

            // One statement, so the insert and the update read the same snapshot. The SET takes every value
            // from src, never from t, which a concurrent write may have changed.
            migrationBuilder.Sql(
                """
                WITH src AS MATERIALIZED (
                    SELECT "Id", "TranslatedText", "SubmittedById", "ApprovedById", "Status", "UpdatedAt"
                    FROM translation."Translations"
                    WHERE "TranslatedText" IS NOT NULL
                ),
                ins AS (
                    INSERT INTO translation."TranslationProposals" (
                        "Id", "TranslationId", "Text", "AuthorId", "CreatedAt", "WrittenAt", "Origin",
                        "CopiedFromProposalId", "Outcome", "DecidedById", "DecidedAt")
                    SELECT
                        uuidv7(), src."Id", src."TranslatedText", src."SubmittedById", src."UpdatedAt", src."UpdatedAt",
                        'Backfill', NULL,
                        CASE WHEN src."Status" = 'Approved' THEN 'Approved' ELSE 'Waiting' END,
                        CASE WHEN src."Status" = 'Approved' THEN src."ApprovedById" END,
                        CASE WHEN src."Status" = 'Approved' THEN src."UpdatedAt" END
                    FROM src
                    RETURNING "Id", "TranslationId"
                )
                UPDATE translation."Translations" AS t
                SET "LiveProposalId" = CASE WHEN src."Status" = 'Approved' THEN ins."Id" END,
                    "WaitingProposalId" = CASE WHEN src."Status" = 'Approved' THEN NULL ELSE ins."Id" END,
                    "ProposalStampAt" = src."UpdatedAt",
                    "ProposalStampNeedsReview" = src."Status" = 'NeedsReview'
                FROM ins
                JOIN src ON src."Id" = ins."TranslationId"
                WHERE t."Id" = ins."TranslationId";
                """);

            // The keys TranslationConfiguration declares, in a form that checks no existing row and so holds
            // its lock only for a moment. ValidateTranslationProposalPointers checks the rows.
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
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The data stays: migrations only go forward (ADR-0023), and Down() runs only in local development.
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
