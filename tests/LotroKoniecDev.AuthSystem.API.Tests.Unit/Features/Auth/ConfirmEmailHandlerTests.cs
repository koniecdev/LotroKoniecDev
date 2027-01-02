using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.SharedKernel.Monads;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Features.Auth;

/// <summary>
/// Each flow that hides whether an address has an account waits for its floor on every exit (ADR-0059 §2).
/// The thrown lookup stands for all of them: it must not answer early either.
/// </summary>
public sealed class ConfirmEmailHandlerTests
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(5);

    private readonly FakeTimeProvider _clock = new();
    private readonly CapturingLogger<ConfirmEmail.Handler> _logger = new();

    [Fact]
    public async Task Handle_ShouldStillWaitForTheFloor_WhenTheLookupThrows()
    {
        // Arrange
        UserManager<ApplicationUser> userManager = Substitute.For<UserManager<ApplicationUser>>(
            Substitute.For<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);
        userManager.FindByEmailAsync(Arg.Any<string>())
            .Returns(Task.FromException<ApplicationUser?>(new InvalidOperationException("The database is down.")));
        ConfirmEmail.Handler sut = CreateSut(userManager);

        // Act
        Task<Result> handling = sut.Handle(new ConfirmEmail.Command("frodo@shire.me", "token"), CancellationToken.None).AsTask();
        bool answeredBeforeTheFloor = handling.IsCompleted;
        _clock.Advance(ResponseTimeFloors.AccountLookup);

        // Assert
        answeredBeforeTheFloor.ShouldBeFalse();
        await Should.ThrowAsync<InvalidOperationException>(() => handling.WaitAsync(CompletionTimeout));
    }

    [Fact]
    public async Task Handle_ShouldWriteItsLogLineBeforeTheFloorEnds_WhenIdentityRefusesAGoodToken()
    {
        // Arrange
        IUserEmailStore<ApplicationUser> store = Substitute.For<IUserEmailStore<ApplicationUser>>();
        store
            .FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ApplicationUser { Id = Guid.NewGuid(), Email = "frodo@shire.me" });
        store
            .UpdateAsync(Arg.Any<ApplicationUser>(), Arg.Any<CancellationToken>())
            .Returns(IdentityResult.Failed(new IdentityErrorDescriber().ConcurrencyFailure()));
        IUserTwoFactorTokenProvider<ApplicationUser> tokenProvider =
            Substitute.For<IUserTwoFactorTokenProvider<ApplicationUser>>();
        tokenProvider
            .ValidateAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<UserManager<ApplicationUser>>(),
                Arg.Any<ApplicationUser>())
            .Returns(true);
        ConfirmEmail.Handler sut = CreateSut(TestUserManager.Create(store, tokenProvider));

        // Act
        Task<Result> handling = sut.Handle(new ConfirmEmail.Command("frodo@shire.me", "token"), CancellationToken.None).AsTask();
        bool answeredBeforeTheFloor = handling.IsCompleted;
        int[] loggedBeforeTheFloor = _logger.Entries.Select(entry => entry.EventId).ToArray();
        _clock.Advance(ResponseTimeFloors.AccountLookup);
        await handling.WaitAsync(CompletionTimeout);

        // Assert
        answeredBeforeTheFloor.ShouldBeFalse();
        loggedBeforeTheFloor.ShouldBe([EventIds.EmailConfirmationFailed]);
    }

    private ConfirmEmail.Handler CreateSut(UserManager<ApplicationUser> userManager) =>
        new(
            new EmailConfirmationService(userManager, new ResponseTimeFloor(_clock)),
            new ConfirmEmail.CommandValidator(),
            _logger);
}
