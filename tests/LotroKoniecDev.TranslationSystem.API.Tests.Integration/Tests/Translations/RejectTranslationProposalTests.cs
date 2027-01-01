using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

/// <summary>The single send-back (#1345, spec 0014), and what every read says about the row after it.</summary>
[Collection("TranslationApi")]
public sealed class RejectTranslationProposalTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string ListRoute = "/api/v1/translations";
    private const string Reason = "Ustalony termin to „Elf wysokiego rodu”.";
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;

    // New ones for every test: the API keeps a profile's id in memory, and each test makes the profiles again.
    private readonly Guid _authorSubject = Guid.CreateVersion7();
    private readonly Guid _reviewerSubject = Guid.CreateVersion7();
    private GameVersionId _versionId;
    private TranslatorId _authorId;
    private TranslatorId _reviewerId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        Translator author = Translator.Create(
            IdentityId.Create(_authorSubject), DisplayName.Create("Anna").Value, email: null, Now).Value;
        Translator reviewer = Translator.Create(
            IdentityId.Create(_reviewerSubject), DisplayName.Create("Artur").Value, email: null, Now).Value;
        dbContext.GameVersions.Add(gameVersion);
        dbContext.Translators.AddRange(author, reviewer);
        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _authorId = author.Id;
        _reviewerId = reviewer.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Reject_TheOnlyPolishOfARow_ShouldReturn204AndShowTheAuthorTheReason()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);

        // Act
        HttpResponseMessage response = await RejectAsync(Reviewer(), row, row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationDetailResponse detail = await DetailAsync(row.Id);
        detail.Status.ShouldBe(TranslationStatus.Untranslated);
        detail.TranslatedText.ShouldBeNull();
        detail.Submitter.ShouldBeNull();
        detail.WaitingProposal.ShouldBeNull();
        TranslationProposalResponse sentBack = detail.RejectedProposal.ShouldNotBeNull();
        sentBack.Text.ShouldBe("Wysoki elf");
        sentBack.Author.Id.ShouldBe(_authorId);
        sentBack.DecidedBy.ShouldNotBeNull().Id.ShouldBe(_reviewerId);
        sentBack.DecidedAt.ShouldNotBeNull();
        sentBack.RejectionReason.ShouldBe(Reason);
        sentBack.Outcome.ShouldBe(TranslationProposalOutcome.Rejected);
    }

    [Fact]
    public async Task Reject_ACorrectionOfAnApprovedRow_ShouldKeepTheTextInTheGameFile()
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedApprovedTextAsync(translation, "Elf wysokiego rodu", _authorId, _reviewerId, Now);
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now.AddMinutes(1));
        });

        // Act
        HttpResponseMessage response = await RejectAsync(Reviewer(), row, row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationDetailResponse detail = await DetailAsync(row.Id);
        detail.Status.ShouldBe(TranslationStatus.Approved);
        detail.TranslatedText.ShouldBe("Elf wysokiego rodu");
        detail.LiveProposal.ShouldNotBeNull().Text.ShouldBe("Elf wysokiego rodu");
        detail.RejectedProposal.ShouldNotBeNull().Text.ShouldBe("Wysoki elf");
        (await GameFileAfterANewApprovalAsync()).ShouldContain($"{FileId}||1||Elf wysokiego rodu||");
    }

    [Fact]
    public async Task Reject_ACorrectionOfANeedsReviewRowWithALiveText_ShouldKeepItsOldPolishOutOfTheGameFile()
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedApprovedTextAsync(translation, "Elf wysokiego rodu", _authorId, _reviewerId, Now);
            ChangeTheEnglish(translation, "High Elves", Now.AddMinutes(1));
            await dbContext.SeedProposalAsync(translation, "Wysokie elfy", _authorId, Now.AddMinutes(2));
        });

        // Act
        HttpResponseMessage response = await RejectAsync(Reviewer(), row, row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationDetailResponse detail = await DetailAsync(row.Id);
        detail.Status.ShouldBe(TranslationStatus.NeedsReview);
        detail.PreviousSourceText.ShouldBe("High Elf");
        (await GameFileAfterANewApprovalAsync()).ShouldNotContain("Elf wysokiego rodu");
    }

    [Theory]
    [InlineData("High Elves")]
    [InlineData("...")]
    public async Task Reject_TheLastPolishOfANeedsReviewRow_ShouldMakeItUntranslatedAndClearTheOldEnglish(string newEnglish)
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now);
            ChangeTheEnglish(translation, newEnglish, Now.AddMinutes(1));
        });

        // Act
        HttpResponseMessage response = await RejectAsync(Reviewer(), row, row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationDetailResponse detail = await DetailAsync(row.Id);
        detail.Status.ShouldBe(TranslationStatus.Untranslated);
        detail.PreviousSourceText.ShouldBeNull();
        detail.RejectedProposal.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(null, "TranslationProposalEntity.RejectionReason.NullOrEmpty")]
    [InlineData("  \r\n ", "TranslationProposalEntity.RejectionReason.NullOrEmpty")]
    [InlineData("too long", "TranslationProposalEntity.RejectionReason.LongerThanAllowed")]
    public async Task Reject_WithNoUsableReason_ShouldReturn400AndChangeNothing(string? reason, string expectedCode)
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);
        string? sent = reason is "too long" ? new string('ż', 1001) : reason;

        // Act
        HttpResponseMessage response = await RejectAsync(Reviewer(), row, row.WaitingProposalId, sent!);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorCodeOfAsync(response)).ShouldBe(expectedCode);
        (await DetailAsync(row.Id)).WaitingProposal.ShouldNotBeNull();
    }

    [Fact]
    public async Task Reject_WithNoProposalId_ShouldReturn400()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);

        // Act
        HttpResponseMessage response = await RejectAsync(Reviewer(), row, TranslationProposalId.Empty, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ErrorCodeOfAsync(response)).ShouldBe("Translations.Validation");
    }

    [Fact]
    public async Task Reject_TheCallersOwnText_ShouldReturn403WithItsOwnCodeAndChangeNothing()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1, _reviewerId);

        // Act
        HttpResponseMessage response = await RejectAsync(Reviewer(), row, row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationProposal.OwnProposal");
        (await DetailAsync(row.Id)).WaitingProposal.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(AuthConstants.Roles.Translator)]
    [InlineData(AuthConstants.Roles.Reviewer)]
    public async Task Reject_WithoutTheAdminRole_ShouldReturn403AndChangeNothing(string role)
    {
        // Arrange: a reviewer gets the right in #1368.
        Translation row = await SeedWaitingAsync(1);

        // Act
        HttpResponseMessage response = await RejectAsync(
            ClientFor(Guid.NewGuid(), role), row, row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await DetailAsync(row.Id)).WaitingProposal.ShouldNotBeNull();
    }

    [Fact]
    public async Task Reject_WithoutAToken_ShouldReturn401()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);

        // Act
        HttpResponseMessage response = await RejectAsync(_factory.CreateClient(), row, row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Reject_AnUnknownRow_ShouldReturn404()
    {
        // Act
        HttpResponseMessage response = await Reviewer().PostAsJsonAsync(
            $"{ListRoute}/{Guid.NewGuid()}/reject",
            new RejectTranslationProposalRequest(Guid.NewGuid(), Reason),
            JsonOptions);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.NotFound");
    }

    [Fact]
    public async Task Reject_ATextThatANewerSaveReplaced_ShouldReturn409AndKeepTheNewerOne()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);
        TranslationProposalId? shown = row.WaitingProposalId;
        await UpdateRowAsync(row.Id, (dbContext, translation) =>
            dbContext.SeedProposalAsync(translation, "Elf wysokiego rodu", _authorId, Now.AddMinutes(1)));

        // Act
        HttpResponseMessage response = await RejectAsync(Reviewer(), row, shown, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.StaleProposal");
        TranslationDetailResponse detail = await DetailAsync(row.Id);
        detail.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Elf wysokiego rodu");
        detail.RejectedProposal.ShouldBeNull();
    }

    [Fact]
    public async Task Reject_ATextThatSomebodyElseSentBack_ShouldReturn409AndKeepTheirReason()
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now);
            await dbContext.SeedRejectionAsync(translation, "Pierwszy powód", _reviewerId, Now.AddMinutes(1));
        });

        // Act
        HttpResponseMessage response = await RejectAsync(
            ClientFor(Guid.NewGuid(), AuthConstants.Roles.Admin), row, row.RejectedProposalId, "Drugi powód");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await DetailAsync(row.Id)).RejectedProposal.ShouldNotBeNull().RejectionReason.ShouldBe("Pierwszy powód");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reject_ARepeatOfTheCallersOwn_ShouldReturn204AndKeepTheFirstReason(bool whileANewerTextWaits)
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);
        TranslationProposalId? sentBack = row.WaitingProposalId;
        HttpClient reviewer = Reviewer();
        (await RejectAsync(reviewer, row, sentBack, "Pierwszy powód")).EnsureSuccessStatusCode();
        if (whileANewerTextWaits)
        {
            await UpdateRowAsync(row.Id, (dbContext, translation) =>
                dbContext.SeedProposalAsync(translation, "Elf", _authorId, DateTimeOffset.UtcNow));
        }

        // Act
        HttpResponseMessage response = await RejectAsync(reviewer, row, sentBack, "Drugi powód");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        TranslationHistoryProposalResponse inTheHistory = (await HistoryAsync(row.Id))
            .Single(entry => entry.Proposal!.Id == sentBack).Proposal!;
        inTheHistory.RejectionReason.ShouldBe("Pierwszy powód");
        ((await DetailAsync(row.Id)).WaitingProposal is not null).ShouldBe(whileANewerTextWaits);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reject_OnARemovedRow_ShouldReturn422(bool aRepeat)
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now);
            if (aRepeat)
            {
                await dbContext.SeedRejectionAsync(translation, Reason, _reviewerId, Now.AddMinutes(1));
            }

            translation.MarkRemoved(_versionId, Now.AddMinutes(2));
        });

        // Act
        HttpResponseMessage response = await RejectAsync(
            Reviewer(), row, aRepeat ? row.RejectedProposalId : row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ErrorCodeOfAsync(response)).ShouldBe("TranslationEntity.CannotRejectRemoved");
    }

    [Fact]
    public async Task Reject_WhenASaveLandsAfterTheRowWasRead_ShouldReturn409AndKeepTheSave()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);
        OtherWriteBeforeTheRowIsSaved interceptor = new(row.Id.Value, _ => UpdateRowAsync(row.Id, (dbContext, translation) =>
            dbContext.SeedProposalAsync(translation, "Elf wysokiego rodu", _authorId, Now.AddMinutes(1))));
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await RejectAsync(
            ClientFor(host, _reviewerSubject, AuthConstants.Roles.Admin), row, row.WaitingProposalId, Reason);

        // Assert
        interceptor.Ran.ShouldBeTrue();
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ErrorCodeOfAsync(response)).ShouldBe("Db.ConcurrencyConflict");
        (await DetailAsync(row.Id)).WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Elf wysokiego rodu");
    }

    [Fact]
    public async Task Reject_WhenTheCommitLandsButItsAnswerIsLost_ShouldReturn204AndNotRunTwice()
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);
        LoseTheFirstCommit interceptor = new(
            afterTheCommit: true, context => context.ChangeTracker.Entries<TranslationProposal>().Any());
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);

        // Act
        HttpResponseMessage response = await RejectAsync(
            ClientFor(host, _reviewerSubject, AuthConstants.Roles.Admin), row, row.WaitingProposalId, Reason);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        interceptor.Commits.ShouldBe(1);
        (await DetailAsync(row.Id)).RejectedProposal.ShouldNotBeNull().RejectionReason.ShouldBe(Reason);
    }

    [Fact]
    public async Task List_WithRejected_ShouldReturnBothKindsOfSentBackRowsWithTheirDate()
    {
        // Arrange
        Translation nothingLive = await SeedAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedProposalAsync(row, "Wysoki elf", _authorId, Now);
            await dbContext.SeedRejectionAsync(row, Reason, _reviewerId, Now.AddMinutes(5));
        });
        Translation withALiveText = await SeedAsync(2, async (dbContext, row) =>
        {
            await dbContext.SeedApprovedTextAsync(row, "Elf wysokiego rodu", _authorId, _reviewerId, Now);
            await dbContext.SeedProposalAsync(row, "Wysoki elf", _authorId, Now.AddMinutes(1));
            await dbContext.SeedRejectionAsync(row, Reason, _reviewerId, Now.AddMinutes(6));
        });
        await SeedWaitingAsync(3);
        await SeedAsync(4, async (dbContext, row) =>
        {
            await dbContext.SeedProposalAsync(row, "Wysoki elf", _authorId, Now);
            await dbContext.SeedRejectionAsync(row, Reason, _reviewerId, Now.AddMinutes(1));
            await dbContext.SeedProposalAsync(row, "Elf wysokiego rodu", _authorId, Now.AddMinutes(2));
        });

        // Act
        PaginationResponse<TranslationListItemResponse> page = await ListAsync(new ListTranslationsRequest(Rejected: true));

        // Assert
        page.Items.Select(item => (item.Id, item.Status, item.RejectedAt)).ShouldBe(
        [
            (nothingLive.Id, TranslationStatus.Untranslated, Now.AddMinutes(5)),
            (withALiveText.Id, TranslationStatus.Approved, Now.AddMinutes(6))
        ]);
        page.Items.ShouldAllBe(item => item.ProposalToApprove == null);
    }

    [Fact]
    public async Task List_WithUntranslated_ShouldReturnASentBackRowWithNothingLive()
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now);
            await dbContext.SeedRejectionAsync(translation, Reason, _reviewerId, Now.AddMinutes(5));
        });

        // Act
        PaginationResponse<TranslationListItemResponse> page = await ListAsync(
            new ListTranslationsRequest(Status: TranslationStatus.Untranslated));

        // Assert
        TranslationListItemResponse item = page.Items.ShouldHaveSingleItem();
        item.Id.ShouldBe(row.Id);
        item.RejectedAt.ShouldBe(Now.AddMinutes(5));
    }

    [Fact]
    public async Task List_Mine_ShouldKeepSentBackRowsInTheirAuthorsListInTheSamePlace()
    {
        // Arrange: Anna wrote three texts one after another; the middle one and the oldest were sent back.
        Translation oldest = await SeedAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedApprovedTextAsync(row, "Elf wysokiego rodu", _reviewerId, _authorId, Now.AddHours(-1));
            await dbContext.SeedProposalAsync(row, "Wysoki elf", _authorId, Now);
        });
        Translation middle = await SeedAsync(2, (dbContext, row) =>
            dbContext.SeedProposalAsync(row, "Wysoki elf", _authorId, Now.AddMinutes(1)));
        Translation newest = await SeedAsync(3, (dbContext, row) =>
            dbContext.SeedProposalAsync(row, "Wysoki elf", _authorId, Now.AddMinutes(2)));
        ListTranslationsRequest mine = new(Mine: true);
        PaginationResponse<TranslationListItemResponse> before = await ListAsync(mine);
        await UpdateRowAsync(oldest.Id, (dbContext, row) =>
            dbContext.SeedRejectionAsync(row, Reason, _reviewerId, Now.AddHours(1)));
        await UpdateRowAsync(middle.Id, (dbContext, row) =>
            dbContext.SeedRejectionAsync(row, Reason, _reviewerId, Now.AddHours(2)));

        // Act
        PaginationResponse<TranslationListItemResponse> after = await ListAsync(mine);
        PaginationResponse<TranslationListItemResponse> afterTheMiddleOne = await ListAsync(
            mine with { After = after.Items.Single(item => item.Id == middle.Id).Place });

        // Assert
        after.Items.Select(item => item.Id).ShouldBe([newest.Id, middle.Id, oldest.Id]);
        after.Items.Select(item => item.Place).ShouldBe(before.Items.Select(item => item.Place));
        afterTheMiddleOne.Items.ShouldHaveSingleItem().Id.ShouldBe(oldest.Id);
    }

    [Fact]
    public async Task List_Mine_ShouldLeaveTheAuthorOfTheLiveTextOutWhileSomebodyElsesCorrectionIsSentBack()
    {
        // Arrange
        await SeedAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedApprovedTextAsync(row, "Elf wysokiego rodu", _authorId, _reviewerId, Now);
            await dbContext.SeedProposalAsync(row, "Wysoki elf", _reviewerId, Now.AddMinutes(1));
            await dbContext.SeedRejectionAsync(row, Reason, _authorId, Now.AddMinutes(2));
        });

        // Act
        PaginationResponse<TranslationListItemResponse> page = await ListAsync(new ListTranslationsRequest(Mine: true));

        // Assert
        page.Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task History_ShouldCarryTheReasonAndTheLiveFlag()
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedApprovedTextAsync(translation, "Elf wysokiego rodu", _authorId, _reviewerId, Now);
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now.AddMinutes(1));
            await dbContext.SeedRejectionAsync(translation, Reason, _reviewerId, Now.AddMinutes(2));
        });

        // Act
        IReadOnlyList<TranslationHistoryEntryResponse> entries = await HistoryAsync(row.Id);

        // Assert
        entries.Select(entry => (entry.Proposal!.Outcome, entry.Proposal.RejectionReason, entry.Proposal.IsLive)).ShouldBe(
        [
            (TranslationProposalOutcome.Rejected, Reason, false),
            (TranslationProposalOutcome.Approved, null, true)
        ]);
    }

    [Theory]
    [InlineData("admin", true)]
    [InlineData("author who is an admin", false)]
    [InlineData("translator", false)]
    [InlineData("reviewer", false)]
    public async Task EveryRead_ShouldOfferTheRejectOnlyToAnAdminWhoDidNotWriteTheText(string caller, bool offered)
    {
        // Arrange
        Translation row = await SeedWaitingAsync(1);
        HttpClient client = caller switch
        {
            "admin" => Reviewer(),
            "author who is an admin" => ClientFor(_authorSubject, AuthConstants.Roles.Admin),
            "reviewer" => ClientFor(Guid.NewGuid(), AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer),
            _ => ClientFor(Guid.NewGuid(), AuthConstants.Roles.Translator)
        };

        // Act
        TranslationDetailResponse detail = await GetHateoasAsync<TranslationDetailResponse>(client, $"{ListRoute}/{row.Id.Value}");
        PaginationResponse<TranslationListItemResponse> list =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(client, ListRoute);
        PaginationResponse<TranslationHistoryEntryResponse> history =
            await GetHateoasAsync<PaginationResponse<TranslationHistoryEntryResponse>>(client, $"{ListRoute}/{row.Id.Value}/history");

        // Assert
        IReadOnlyCollection<LinkDto>[] linksOfTheText =
        [
            detail.WaitingProposal!.Links,
            list.Items.Single().ProposalToApprove!.Links,
            history.Items.Single().Proposal!.Links
        ];
        linksOfTheText.ShouldAllBe(links => links.Any(link => link.Rel == Rels.Reject) == offered);
    }

    [Fact]
    public async Task ASentBackText_ShouldOfferNoAction()
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now);
            await dbContext.SeedRejectionAsync(translation, Reason, _reviewerId, Now.AddMinutes(1));
        });

        // Act
        TranslationDetailResponse detail = await GetHateoasAsync<TranslationDetailResponse>(
            Reviewer(), $"{ListRoute}/{row.Id.Value}");

        // Assert
        detail.RejectedProposal.ShouldNotBeNull().Links.ShouldBeEmpty();
        detail.Links.Select(link => link.Rel).ShouldContain(Rels.Upsert);
    }

    [Fact]
    public async Task Save_AfterASendBack_ShouldEndTheLabelAndWaitAgain()
    {
        // Arrange
        Translation row = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now);
            await dbContext.SeedRejectionAsync(translation, Reason, _reviewerId, Now.AddMinutes(1));
        });

        // Act
        HttpResponseMessage response = await ClientFor(_authorSubject, AuthConstants.Roles.Translator)
            .SaveTranslatedTextAsync(row.Id, "Elf wysokiego rodu", await _factory.ShownTextTagAsync(row.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse detail = await DetailAsync(row.Id);
        detail.RejectedProposal.ShouldBeNull();
        detail.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Elf wysokiego rodu");
        (await ListAsync(new ListTranslationsRequest(Rejected: true))).Items.ShouldBeEmpty();
    }

    [Fact]
    public async Task Fill_FromAnIdenticalRow_ShouldEndTheLabelOfASentBackRow()
    {
        // Arrange: a sent-back row with nothing live takes a copy, like any other row with no Polish.
        Translation sentBack = await SeedAsync(1, async (dbContext, translation) =>
        {
            await dbContext.SeedProposalAsync(translation, "Wysoki elf", _authorId, Now);
            await dbContext.SeedRejectionAsync(translation, Reason, _reviewerId, Now.AddMinutes(1));
        });
        Translation twin = await SeedAsync(2, (_, _) => Task.CompletedTask);

        // Act
        HttpResponseMessage response = await ClientFor(_authorSubject, AuthConstants.Roles.Translator)
            .SendWithTextTagAsync(
                HttpMethod.Post,
                $"{ListRoute}/{twin.Id.Value}/fill-identical",
                new FillIdenticalTranslationsRequest("Elf wysokiego rodu"),
                await _factory.ShownTextTagAsync(twin.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse detail = await DetailAsync(sentBack.Id);
        detail.RejectedProposal.ShouldBeNull();
        detail.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Elf wysokiego rodu");
    }

    public RejectTranslationProposalTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Task<HttpResponseMessage> RejectAsync(
        HttpClient client, Translation row, TranslationProposalId? proposalId, string reason) =>
        client.PostAsJsonAsync(
            $"{ListRoute}/{row.Id.Value}/reject",
            new RejectTranslationProposalRequest(proposalId!.Value.Value, reason),
            JsonOptions);

    private static async Task<T> GetHateoasAsync<T>(HttpClient client, string uri)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, uri);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));
        HttpResponseMessage response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }

    private static async Task<string?> ErrorCodeOfAsync(HttpResponseMessage response)
    {
        using JsonDocument problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return problem.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private void ChangeTheEnglish(Translation row, string english, DateTimeOffset at) =>
        row.ApplySourceChange(TranslationSource.Create(english, null, null).Value, _versionId, at);

    private async Task<Translation> SeedAsync(
        long gossipId,
        Func<ApplicationWriteDbContext, Translation, Task> steps,
        string english = "High Elf")
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(english, null, null).Value,
            _versionId,
            Now).Value;

        await dbContext.SaveRowFirstAsync(row);
        await steps(dbContext, row);
        await dbContext.SaveChangesAsync();
        return row;
    }

    private Task<Translation> SeedWaitingAsync(long gossipId, TranslatorId? author = null) =>
        SeedAsync(gossipId, (dbContext, row) => dbContext.SeedProposalAsync(row, "Wysoki elf", author ?? _authorId, Now));

    private async Task UpdateRowAsync(TranslationId id, Func<ApplicationWriteDbContext, Translation, Task> change)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        await change(dbContext, row);
        await dbContext.SaveChangesAsync();
    }

    private async Task<TranslationDetailResponse> DetailAsync(TranslationId id) =>
        (await ClientFor(_authorSubject, AuthConstants.Roles.Translator)
            .GetFromJsonAsync<TranslationDetailResponse>($"{ListRoute}/{id.Value}", JsonOptions))!;

    private HttpClient Reviewer() => ClientFor(_reviewerSubject, AuthConstants.Roles.Admin);

    private HttpClient ClientFor(Guid subject, params string[] roles) => ClientFor(_factory, subject, roles);

    private static HttpClient ClientFor(WebApplicationFactory<Program> host, Guid subject, params string[] roles)
    {
        HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessTokenWithRoles(subject, roles));
        return client;
    }

    private async Task<PaginationResponse<TranslationListItemResponse>> ListAsync(ListTranslationsRequest request) =>
        (await ClientFor(_authorSubject, AuthConstants.Roles.Translator)
            .GetFromJsonAsync<PaginationResponse<TranslationListItemResponse>>(
                QueryHelpers.AddQueryString(ListRoute, request.ToQueryParameters()), JsonOptions))!;

    private async Task<IReadOnlyList<TranslationHistoryEntryResponse>> HistoryAsync(TranslationId id) =>
        [.. (await ClientFor(_authorSubject, AuthConstants.Roles.Translator)
            .GetFromJsonAsync<PaginationResponse<TranslationHistoryEntryResponse>>(
                $"{ListRoute}/{id.Value}/history", JsonOptions))!.Items];

    /// <summary>A reject rebuilds nothing, so an approve of another row makes the file that shows its effect.</summary>
    private async Task<string> GameFileAfterANewApprovalAsync()
    {
        Translation other = await SeedWaitingAsync(99);
        (await Reviewer().PostAsJsonAsync(
            $"{ListRoute}/{other.Id.Value}/approve",
            new ApproveTranslationRequest(other.WaitingProposalId!.Value.Value, other.UpdatedAt),
            JsonOptions)).EnsureSuccessStatusCode();

        (_, string file) = await TranslationFileDownloadPolling.DownloadWhenConvergedAsync(
            _factory.CreateClient(),
            "/api/v1/translation-files/pl",
            (download, content) => download.IsSuccessStatusCode && content.Contains($"{FileId}||99||"));
        return file;
    }
}
