using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Persistence;

/// <summary>
/// A load through the write context brings the whole entry and none of its history (ADR-0079 §5). The history
/// keeps the text before and after each change, missing parts included, and the entry it names (ADR-0090).
/// </summary>
[Collection("TranslationApi")]
public sealed class GlossaryEntryLoadTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;
    private Translator _author = null!;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

        _author = Translator.Create(IdentityId.Create(), DisplayName.Create("Glossary Author").Value, email: null, Now).Value;
        await InContextAsync(async dbContext =>
        {
            dbContext.Add(_author);
            await dbContext.SaveChangesAsync();
        });
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Load_NewEntryWithEveryPart_ShouldBringItWithoutItsHistory()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(
            Text("Auctioneer", "Licytator", "nazwa zawodu", ["Licytatorka", "Licytatorki"], warnsWhenMissing: false), _author.Id, Now);
        await InsertAsync(entry);

        await InContextAsync(async dbContext =>
        {
            // Act
            GlossaryEntry loaded = await dbContext.GlossaryEntries.SingleAsync();

            // Assert
            loaded.Id.ShouldBe(entry.Id);
            loaded.EnglishTerm.ShouldBe(entry.EnglishTerm);
            loaded.PolishTerm.ShouldBe(entry.PolishTerm);
            loaded.Note.ShouldBe(entry.Note);
            loaded.OtherPolishForms.Forms.ShouldBe(["Licytatorka", "Licytatorki"]);
            loaded.WarnsWhenMissing.ShouldBeFalse();
            loaded.MatchText.ShouldBe("auctioneer");
            loaded.IsRemoved.ShouldBeFalse();
            loaded.Version.ShouldBe(1);
            loaded.NewChanges.ShouldBeEmpty();
            dbContext.ChangeTracker.HasChanges().ShouldBeFalse();
        });
    }

    [Fact]
    public async Task Load_AfterAChangeAndARemoval_ShouldKeepEveryChangeWithItsTexts()
    {
        // Arrange
        GlossaryEntryText first = Text("Shirriff", "Szeryf", note: null, [], warnsWhenMissing: true);
        GlossaryEntryText second = Text("Shirriff", "Szeryf Shire", "strażnik porządku", ["Szeryfka"], warnsWhenMissing: true);
        GlossaryEntry entry = GlossaryEntry.Create(first, _author.Id, Now);
        await InsertAsync(entry);
        await InContextAsync(async dbContext =>
        {
            GlossaryEntry loaded = await dbContext.GlossaryEntries.SingleAsync();
            loaded.Change(second, _author.Id, loaded.Version, Now.AddHours(1)).IsSuccess.ShouldBeTrue();
            await dbContext.SaveChangesAsync();
        });
        await InContextAsync(async dbContext =>
        {
            GlossaryEntry loaded = await dbContext.GlossaryEntries.SingleAsync();
            loaded.Remove(_author.Id, Now.AddHours(2));
            await dbContext.SaveChangesAsync();
        });

        await InContextAsync(async dbContext =>
        {
            // Act
            GlossaryEntry loaded = await dbContext.GlossaryEntries.SingleAsync();
            List<GlossaryChange> changes = await dbContext.GlossaryChanges.OrderBy(change => change.ChangedAt).ToListAsync();

            // Assert
            loaded.IsRemoved.ShouldBeTrue();
            loaded.Note.ShouldBe(second.Note);
            changes.Select(change => change.Kind)
                .ShouldBe([GlossaryChangeKind.Created, GlossaryChangeKind.Changed, GlossaryChangeKind.Removed]);
            changes.Select(change => change.Before).ShouldBe([null, first, second]);
            changes.Select(change => change.After).ShouldBe([first, second, null]);
            changes.ShouldAllBe(change => change.EntryId == entry.Id);
            loaded.Version.ShouldBe(3);
        });
    }

    [Fact]
    public async Task Delete_AnEntryWithAHistory_ShouldBeRefusedByTheDatabase()
    {
        // Arrange
        await InsertAsync(GlossaryEntry.Create(Text("Shirriff", "Szeryf", note: null, [], warnsWhenMissing: true), _author.Id, Now));

        await InContextAsync(async dbContext =>
        {
            dbContext.Remove(await dbContext.GlossaryEntries.SingleAsync());

            // Act
            DbUpdateException refusal = await Should.ThrowAsync<DbUpdateException>(() => dbContext.SaveChangesAsync());

            // Assert
            refusal.InnerException.ShouldBeOfType<PostgresException>()
                .ConstraintName.ShouldBe("FK_GlossaryChanges_GlossaryEntries_EntryId");
        });
    }

    public GlossaryEntryLoadTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static GlossaryEntryText Text(
        string englishTerm, string polishTerm, string? note, string[] otherPolishForms, bool warnsWhenMissing) =>
        GlossaryEntryText.Create(englishTerm, polishTerm, note, otherPolishForms, warnsWhenMissing).Value;

    private Task InsertAsync(GlossaryEntry entry) =>
        InContextAsync(async dbContext =>
        {
            dbContext.Add(entry);
            await dbContext.SaveChangesAsync();
        });

    private async Task InContextAsync(Func<ApplicationWriteDbContext, Task> work)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        await work(scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>());
    }
}
