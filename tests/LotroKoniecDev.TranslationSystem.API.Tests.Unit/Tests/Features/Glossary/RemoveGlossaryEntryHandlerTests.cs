using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Features.Glossary;
using LotroKoniecDev.TranslationSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Repositories;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.Abstractions;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Glossary;

public sealed class RemoveGlossaryEntryHandlerTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);

    private readonly IGlossaryEntryRepository _glossaryEntryRepository = Substitute.For<IGlossaryEntryRepository>();
    private readonly IUnitOfWork _unitOfWork = Substitute.For<IUnitOfWork>();

    [Fact]
    public async Task Handle_WhenAnotherWriteLandsBeforeBothSaves_ShouldLetTheSecondConflictOut()
    {
        // Arrange: one more save would land, so a handler that never stops trying would report a success.
        GlossaryEntryText text = GlossaryEntryText.Create(
            "Shirriff", "Szeryf", note: null, otherPolishForms: [], warnsWhenMissing: true).Value;
        _glossaryEntryRepository.GetByIdAsync(Arg.Any<GlossaryEntryId>(), Arg.Any<CancellationToken>())
            .Returns(_ => Maybe<GlossaryEntry>.From(GlossaryEntry.Create(text, TranslatorId.Create(), Now)));
        _unitOfWork.SaveChangesInTransactionAsync(Arg.Any<Func<CancellationToken, Task<bool>>>(), Arg.Any<CancellationToken>())
            .Returns(
                _ => throw new DbUpdateConcurrencyException("the second write"),
                _ => throw new DbUpdateConcurrencyException("the third write"),
                _ => Task.CompletedTask);
        RemoveGlossaryEntry.Handler handler = new(
            new RemoveGlossaryEntry.Validator(),
            _glossaryEntryRepository,
            _unitOfWork,
            new StubTranslatorProvisioner(Result.Success(TranslatorId.Create())),
            new FakeReadDbContext([]),
            new FakeTimeProvider(Now));

        // Act
        DbUpdateConcurrencyException exception = await Should.ThrowAsync<DbUpdateConcurrencyException>(
            async () => await handler.Handle(new RemoveGlossaryEntry.Command(GlossaryEntryId.Create()), CancellationToken.None));

        // Assert: the API turns it into a 409, so the page asks to try again.
        exception.Message.ShouldBe("the third write");
    }
}
