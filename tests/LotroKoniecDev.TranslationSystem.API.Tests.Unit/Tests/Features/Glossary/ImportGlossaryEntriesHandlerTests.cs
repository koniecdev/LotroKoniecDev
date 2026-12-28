using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.Glossary;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using Npgsql;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Glossary;

public sealed class ImportGlossaryEntriesHandlerTests
{
    private static readonly ImportGlossaryEntries.Command OneTerm = new([new CreateGlossaryEntryRequest("Shirriff", "Szeryf")]);

    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();

    [Fact]
    public async Task Handle_WhenOtherWritesTakeAPairBeforeBothSaves_ShouldLetTheSecondRefusalOut()
    {
        // Arrange: one more save would land, so a handler that never stops trying would report a success.
        DbUpdateException secondRefusal = UniqueViolationOn(GlossaryEntryIndexNames.OneEntryPerPair);
        _unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(
                _ => throw UniqueViolationOn(GlossaryEntryIndexNames.OneEntryPerPair),
                _ => throw secondRefusal,
                _ => Task.CompletedTask);

        // Act
        DbUpdateException exception = await Should.ThrowAsync<DbUpdateException>(
            async () => await CreateHandler().Handle(OneTerm, CancellationToken.None));

        // Assert: the API turns it into a 409. Nothing was added, and the file can be sent again.
        exception.ShouldBeSameAs(secondRefusal);
    }

    [Fact]
    public async Task Handle_WhenTheSaveBreaksAnotherRule_ShouldLetTheErrorOutAtOnce()
    {
        // Arrange: a second save would land, so a handler that tries again after any error would hide a bug.
        DbUpdateException bug = UniqueViolationOn("PK_GlossaryEntries");
        _unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(_ => throw bug, _ => Task.CompletedTask);

        // Act
        DbUpdateException exception = await Should.ThrowAsync<DbUpdateException>(
            async () => await CreateHandler().Handle(OneTerm, CancellationToken.None));

        // Assert
        exception.ShouldBeSameAs(bug);
    }

    private ImportGlossaryEntries.Handler CreateHandler() =>
        new(
            new ImportGlossaryEntries.Validator(),
            Substitute.For<IGlossaryEntryRepository>(),
            _unitOfWork,
            new StubTranslatorProvisioner(Result.Success(TranslatorId.Create())),
            new FakeReadDbContext([]),
            new FakeTimeProvider());

    private static DbUpdateException UniqueViolationOn(string constraintName) =>
        new(
            "An error occurred while saving the entity changes.",
            new PostgresException(
                "duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation, constraintName: constraintName));
}
