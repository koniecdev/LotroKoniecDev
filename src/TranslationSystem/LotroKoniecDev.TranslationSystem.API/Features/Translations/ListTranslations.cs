using System.Diagnostics;
using System.Globalization;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Text;
using System.Text.RegularExpressions;
using LotroKoniecDev.Hateoas.ContentNegotiation;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.API.Auth;
using LotroKoniecDev.TranslationSystem.API.Auth.CurrentUserAccessing;
using LotroKoniecDev.TranslationSystem.API.Common;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.API.Hateoas.PaginationLinkFactories;
using LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.ReadDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The editor's list (spec 0001), without soft-removed rows; <c>status=NeedsReview</c> is the "needs
/// retranslation" view. Anyone may read it (#309), because game texts and their translations are public
/// by nature; every action still needs a login, so other callers get no action links. A caller with no
/// user gets no author either (#1543). <c>conflictsOnly</c> keeps the translated rows whose identical
/// English has two or more different Polish texts (#1347). <c>match</c> picks how the search term must match (#1477).
/// <c>mine</c> keeps the rows whose shown Polish text the caller wrote (the waiting proposal, else the live
/// one); the caller comes from the token, and a caller with no token or no translator profile gets an empty
/// page (#1491, spec 0014). <c>changeWaiting</c> keeps the approved rows with a newer waiting proposal
/// („Poprawka czeka”, spec 0014). <c>after</c> is a row's place: the rows after it come back, with the page
/// they start on (ADR-0077, #1490).
/// </summary>
internal sealed class ListTranslations : IEndpoint
{
    /// <summary>
    /// <see cref="OutOfStep"/> names the rows the previous app revision wrote, which take no action until #1388
    /// (spec 0014, "The deploy window"); the link factory reads it, so the Contracts DTO stays free of it.
    /// </summary>
    internal sealed record QueryResult(
        PaginationResponse<TranslationListItemResponse> Page,
        IReadOnlySet<TranslationId> OutOfStep);

    /// <summary>
    /// <see cref="ListTranslationsRequest"/> already holds the page limits, and the endpoint is the only
    /// place that builds this query. <see cref="Caller"/> is the token's subject, never a value from the
    /// address; without one, the items carry no author.
    /// </summary>
    internal sealed record Query(
        string? Search,
        TranslationStatus? Status,
        int Page,
        int PageSize,
        string? Sort,
        bool ConflictsOnly,
        TranslationSearchMatch Match,
        bool Mine,
        string? After,
        bool ChangeWaiting,
        ValueMaybe<IdentityId> Caller)
        : IQuery<Result<QueryResult>>, IPaginationable, ISortable;

    internal sealed class Handler : IQueryHandler<Query, Result<QueryResult>>
    {
        private const string LikeEscapeCharacter = "\\";

        /// <summary>
        /// PostgreSQL regex syntax, not .NET's: Npgsql sends the pattern to PostgreSQL as <c>~*</c>. A word
        /// edge is a lookaround, because <c>\m</c> and <c>\M</c> never match a term that starts or ends
        /// with a non-letter, such as <c>Ring[E]</c>.
        /// </summary>
        private const string WordStart = "(?<![[:alnum:]_])";

        private const string WordEnd = "(?![[:alnum:]_])";

        private const string TextStart = "^\\s*";

        /// <summary>
        /// White space at the end, and one grammar mark such as <c>[E]</c> or <c>[mn]</c>: 1 to 4 ASCII
        /// letters. Longer bracket text is not a mark, so it must be typed.
        /// </summary>
        private const string TextEnd = "\\s*(\\[[A-Za-z]{1,4}\\])?\\s*$";

        private readonly IApplicationReadDbContext _readDbContext;

        public Handler(IApplicationReadDbContext readDbContext)
        {
            _readDbContext = readDbContext;
        }

        public async ValueTask<Result<QueryResult>> Handle(
            Query query,
            CancellationToken cancellationToken)
        {
            // Binding takes a number or a comma list too, so match=7 arrives here as an undefined value.
            if (!Enum.IsDefined(query.Match))
            {
                return Result.Failure<QueryResult>(new Error(
                    "Translations.UnknownSearchMatch",
                    $"Search match '{query.Match}' is not supported; use Contains, WholeWord or WholeText.",
                    TypeOfError.Validation));
            }

            TranslationListOrder? order = string.IsNullOrWhiteSpace(query.Sort)
                ? TranslationListOrder.For(query.Mine)
                : null;

            Expression<Func<TranslationReadModel, bool>>? isAfterPlace = null;
            if (!string.IsNullOrWhiteSpace(query.After))
            {
                if (order is null)
                {
                    return Result.Failure<QueryResult>(new Error(
                        "Translations.AfterWithSort",
                        "'after' works only with the list's default order; leave out 'sort'.",
                        TypeOfError.Validation));
                }

                if (!order.TryReadPlace(query.After, out isAfterPlace))
                {
                    return Result.Failure<QueryResult>(new Error(
                        "Translations.UnreadablePlace",
                        "'after' is not a place this list wrote for this order.",
                        TypeOfError.Validation));
                }
            }

            IQueryable<TranslationReadModel> filtered = _readDbContext.Translations
                .Where(translation => translation.RemovedInVersion == null);

            if (query.Mine)
            {
                // A profile, not a role: an admin's own saves are theirs too.
                TranslatorId? callerTranslatorId = await FindCallerTranslatorIdAsync(query.Caller, cancellationToken);
                if (callerTranslatorId is not { } translatorId)
                {
                    return Result.Success(new QueryResult(
                        EmptyPage(query, startsAfterAPlace: isAfterPlace is not null), new HashSet<TranslationId>()));
                }

                filtered = WhereTheShownProposalIsBy(filtered, translatorId);
            }

            if (query.ChangeWaiting)
            {
                // A row with a waiting pointer always has a stamp, so the equality is "in step": a row the
                // previous app revision wrote may hold a stale pointer (spec 0014).
                filtered = filtered.Where(translation => translation.Status == TranslationStatus.Approved
                                                         && translation.WaitingProposalId != null
                                                         && translation.ProposalStampAt == translation.UpdatedAt);
            }

            if (query.Status is { } status)
            {
                filtered = filtered.Where(translation => translation.Status == status);
            }

            if (!string.IsNullOrWhiteSpace(query.Search))
            {
                filtered = WhereTheSearchMatches(filtered, query.Search.Trim(), query.Match);
            }

            if (query.ConflictsOnly)
            {
                filtered = WhereTheIdenticalEnglishHasDifferentPolish(filtered);
            }

            int totalCount = await filtered.CountAsync(cancellationToken);

            Expression<Func<TranslationReadModel, TranslationListRow>> toListRow = query.Caller.HasNoValue
                ? TranslationProjections.ToVisitorListRow
                : TranslationProjections.ToListRow;

            List<TranslationListRow> rows;
            int page;
            if (order is not null && isAfterPlace is not null)
            {
                IQueryable<TranslationReadModel> afterPlace = filtered.Where(isAfterPlace);
                int afterCount = await afterPlace.CountAsync(cancellationToken);
                rows = await order.Sort(afterPlace)
                    .Take(query.PageSize)
                    .Select(toListRow)
                    .ToListAsync(cancellationToken);
                page = PageOfFirstRowAfterPlace(totalCount, afterCount, query.PageSize, rows.Count > 0);
            }
            else
            {
                rows = await Order(filtered, query.Sort, order)
                    .ApplyPagination(query.Page, query.PageSize)
                    .Select(toListRow)
                    .ToListAsync(cancellationToken);
                page = query.Page;
            }

            PaginationResponse<TranslationListItemResponse> response = new()
            {
                Items = [.. rows.Select(row => row.Item with
                {
                    ProposalToApprove = row.ProposalToApprove,
                    Place = order?.PlaceOf(row.Item.FileId, row.Item.GossipId, row.ShownWrittenAt ?? row.Item.UpdatedAt)
                })],
                Page = page,
                PageSize = query.PageSize,
                TotalCount = totalCount
            };

            HashSet<TranslationId> outOfStep = [.. rows.Where(row => row.IsOutOfStep).Select(row => row.Item.Id)];
            return Result.Success(new QueryResult(response, outOfStep));
        }

        /// <summary>
        /// An explicit sort always wins: <paramref name="order"/> is null exactly when one is set. Without
        /// one, "mine" shows the newest written text first (#1491, spec 0014).
        /// </summary>
        private static IQueryable<TranslationReadModel> Order(
            IQueryable<TranslationReadModel> filtered,
            string? sort,
            TranslationListOrder? order) =>
            order?.Sort(filtered)
            ?? filtered.ApplyMultipleSorting(
                sort ?? string.Empty,
                GetSortProperty,
                translation => translation.FileId,
                translation => translation.GossipId);

        /// <summary>
        /// The rows that are not after the place come first, so they decide the page (ADR-0077). With no row
        /// after the place it is the last page, or 1 for an empty list. The two counts can disagree by a row
        /// under a concurrent write, so the page stays inside the pages that exist.
        /// </summary>
        private static int PageOfFirstRowAfterPlace(int totalCount, int afterCount, int pageSize, bool anyRowAfter)
        {
            int lastPage = Math.Max((totalCount + pageSize - 1) / pageSize, ListTranslationsRequest.FirstPage);
            if (!anyRowAfter)
            {
                return lastPage;
            }

            return Math.Clamp((totalCount - afterCount) / pageSize + 1, ListTranslationsRequest.FirstPage, lastPage);
        }

        /// <summary>
        /// The rows whose shown proposal (the waiting one, else the live one) the caller wrote. The caller's
        /// waiting and approved proposals narrow the rows first; for an author of thousands of texts PostgreSQL
        /// scans the table instead (43 ms at prod size, spec 0014). The exact test then reads the row's two
        /// proposals.
        /// </summary>
        private IQueryable<TranslationReadModel> WhereTheShownProposalIsBy(
            IQueryable<TranslationReadModel> filtered,
            TranslatorId translatorId)
        {
            IQueryable<TranslationId> candidateRows = _readDbContext.TranslationProposals
                .Where(proposal => proposal.AuthorId == translatorId
                                   && (proposal.Outcome == TranslationProposalOutcome.Waiting
                                       || proposal.Outcome == TranslationProposalOutcome.Approved))
                .Select(proposal => proposal.TranslationId);

            // A row the previous app revision wrote may hold stale pointers, so it is left out until #1388
            // reconciles it, as "Poprawka czeka" leaves it out (spec 0014). Every row with a pointer has a stamp.
            return filtered.Where(translation => candidateRows.Contains(translation.Id)
                                                 && translation.ProposalStampAt == translation.UpdatedAt
                                                 && (translation.WaitingProposalId != null
                                                     ? translation.WaitingProposal!.AuthorId == translatorId
                                                     : translation.LiveProposal!.AuthorId == translatorId));
        }

        private static PaginationResponse<TranslationListItemResponse> EmptyPage(Query query, bool startsAfterAPlace) => new()
        {
            Items = [],
            Page = startsAfterAPlace ? ListTranslationsRequest.FirstPage : query.Page,
            PageSize = query.PageSize,
            TotalCount = 0
        };

        private async Task<TranslatorId?> FindCallerTranslatorIdAsync(
            ValueMaybe<IdentityId> caller,
            CancellationToken cancellationToken)
        {
            if (caller.HasNoValue)
            {
                return null;
            }

            IdentityId identityId = caller.Value;
            return await _readDbContext.Translators
                .Where(profile => profile.IdentityId == identityId)
                .Select(profile => (TranslatorId?)profile.Id)
                .FirstOrDefaultAsync(cancellationToken);
        }

        /// <summary>
        /// An unknown key falls back to <c>FileId</c>, so a typo still returns a list. <c>submittedAt</c>
        /// means <c>UpdatedAt</c>. <c>status</c> sorts by the enum's name, because the column stores it.
        /// </summary>
        private static Expression<Func<TranslationReadModel, object>> GetSortProperty(string propertyName)
            => propertyName.ToLower(CultureInfo.InvariantCulture) switch
            {
                "fileid" => translation => translation.FileId,
                "gossipid" => translation => translation.GossipId,
                "status" => translation => translation.Status,
                "submittedat" => translation => translation.UpdatedAt,
                _ => translation => translation.FileId
            };

        /// <summary>
        /// One grouped subquery over the whole live table, so status and search never hide half of a group;
        /// a per-row "another row differs" check took 9 s on the production table (#1347). Untranslated
        /// rows are left out on both sides: they have nothing to fix and are never a different Polish.
        /// On top of one pass over the table, the cost grows with the number of translated rows.
        /// </summary>
        private IQueryable<TranslationReadModel> WhereTheIdenticalEnglishHasDifferentPolish(
            IQueryable<TranslationReadModel> filtered)
        {
            IQueryable<string> conflictingSourceTexts = _readDbContext.Translations
                .Where(translation => translation.RemovedInVersion == null && translation.TranslatedText != null)
                .GroupBy(translation => translation.SourceText)
                .Where(group => group.Select(translation => translation.TranslatedText).Distinct().Count() > 1)
                .Select(group => group.Key);

            return filtered.Where(translation =>
                translation.TranslatedText != null
                && conflictingSourceTexts.Contains(translation.SourceText));
        }

        private static IQueryable<TranslationReadModel> WhereTheSearchMatches(
            IQueryable<TranslationReadModel> filtered,
            string term,
            TranslationSearchMatch match)
        {
            // Numbers appear in game texts too, so an id match only adds rows to the text match, in every mode
            // (#1406). EF drops the comparisons whose value is null, so a text term keeps the plain text query.
            TranslationSearchIds ids = TranslationSearchTermParser.Parse(term);
            int? fileId = ids.FileId;
            long? gossipId = ids.GossipId;
            int? pairFileId = ids.PairFileId;
            long? pairGossipId = ids.PairGossipId;

            if (match is TranslationSearchMatch.Contains)
            {
                // LOTRO source text contains both % and _, so they must match themselves.
                string likePattern = $"%{EscapeLike(term)}%";
                return filtered.Where(translation =>
                    EF.Functions.ILike(translation.SourceText, likePattern, LikeEscapeCharacter)
                    || translation.TranslatedText != null
                       && EF.Functions.ILike(translation.TranslatedText, likePattern, LikeEscapeCharacter)
                    || fileId != null && translation.FileId == fileId
                    || gossipId != null && translation.GossipId == gossipId
                    || pairFileId != null
                       && pairGossipId != null
                       && translation.FileId == pairFileId
                       && translation.GossipId == pairGossipId);
            }

            string escapedTerm = EscapeRegex(term);
            string regexPattern = match switch
            {
                TranslationSearchMatch.WholeWord => $"{WordStart}{escapedTerm}{WordEnd}",
                TranslationSearchMatch.WholeText => $"{TextStart}{escapedTerm}{TextEnd}",
                _ => throw new UnreachableException($"Search match '{match}' has no regex pattern.")
            };

            // The options stay a literal: Npgsql translates IsMatch only when they are a constant.
            return filtered.Where(translation =>
                Regex.IsMatch(translation.SourceText, regexPattern, RegexOptions.IgnoreCase)
                || translation.TranslatedText != null
                   && Regex.IsMatch(translation.TranslatedText, regexPattern, RegexOptions.IgnoreCase)
                || fileId != null && translation.FileId == fileId
                || gossipId != null && translation.GossipId == gossipId
                || pairFileId != null
                   && pairGossipId != null
                   && translation.FileId == pairFileId
                   && translation.GossipId == pairGossipId);
        }

        private static string EscapeLike(string term)
            => term
                .Replace("\\", "\\\\")
                .Replace("%", "\\%")
                .Replace("_", "\\_");

        /// <summary>
        /// In PostgreSQL's regex syntax a backslash before an ASCII character that is not a letter or a
        /// digit means that character itself, and every special character is ASCII. A backslash before a
        /// letter is an escape (<c>\d</c>), so letters and digits stay bare. Non-ASCII characters stay bare
        /// too: a backslash between the two halves of an emoji breaks the text, and Npgsql then fails the
        /// request.
        /// </summary>
        private static string EscapeRegex(string term)
        {
            StringBuilder escaped = new(term.Length * 2);
            foreach (char character in term)
            {
                if (char.IsAscii(character) && !char.IsAsciiLetterOrDigit(character))
                {
                    escaped.Append('\\');
                }

                escaped.Append(character);
            }

            return escaped.ToString();
        }
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapGet("/api/v1/translations", async (
                [AsParameters] ListTranslationsRequest request,
                IQueryHandler<Query, Result<QueryResult>> handler,
                ITranslationAggregateLinkFactory translationLinkFactory,
                IPaginationLinkFactory paginationLinkFactory,
                ICurrentUserAccessor currentUserAccessor,
                ClaimsPrincipal user,
                CancellationToken cancellationToken) =>
            {
                Query query = new(
                    request.Search,
                    request.Status,
                    request.Page,
                    request.PageSize,
                    request.Sort,
                    request.ConflictsOnly,
                    request.Match,
                    request.Mine,
                    request.After,
                    request.ChangeWaiting,
                    currentUserAccessor.MaybeIdentityId);

                Result<QueryResult> result = await handler.Handle(query, cancellationToken);

                if (result.IsFailure)
                {
                    return Results.Problem(result.Error.ToProblemDetails());
                }

                PaginationResponse<TranslationListItemResponse> response = result.Value.Page;
                IReadOnlySet<TranslationId> outOfStep = result.Value.OutOfStep;
                bool callerIsAdmin = user.IsInRole(AuthConstants.Roles.Admin);
                bool callerIsTranslator = callerIsAdmin || user.IsInRole(AuthConstants.Roles.Translator);

                return HateoasResults.Ok(response, async paged =>
                {
                    foreach (TranslationListItemResponse item in paged.Items)
                    {
                        bool isOutOfStep = outOfStep.Contains(item.Id);
                        item.Links = await translationLinkFactory.CreateTranslationLinksAsync(
                            item.Id, isRemoved: false, isOutOfStep, callerIsTranslator);

                        if (item.ProposalToApprove is { } proposal)
                        {
                            proposal.Links = await translationLinkFactory.CreateProposalLinksAsync(
                                item.Id, proposal.Outcome, item.Status, isRemoved: false, isOutOfStep, callerIsAdmin);
                        }
                    }

                    paged.Links =
                    [
                        .. await paginationLinkFactory.CreatePaginationLinksAsync(
                            nameof(ListTranslations),
                            paged,
                            request.ToQueryParameters,
                            string.IsNullOrWhiteSpace(request.After) ? null : request.ToQueryParameters()),
                        .. await translationLinkFactory.CreateCollectionLinksAsync(callerIsAdmin)
                    ];
                });
            })
            .WithName(nameof(ListTranslations))
            .WithTags("Translations")
            .AllowAnonymous()
            .Produces<PaginationResponse<TranslationListItemResponse>>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);
    }
}
