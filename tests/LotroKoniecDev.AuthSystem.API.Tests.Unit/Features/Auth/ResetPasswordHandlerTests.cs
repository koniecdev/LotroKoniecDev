using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.API.Services.Sessions;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.SharedKernel.Monads;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Features.Auth;

public sealed class ResetPasswordHandlerTests
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Only a real account causes this line, so writing it after the floor would show in the time of the
    /// answer (ADR-0059).
    /// </summary>
    [Fact]
    public async Task Handle_ShouldWriteItsLogLineBeforeTheFloorEnds_WhenTheDeletionIsScheduled()
    {
        // Arrange
        FakeTimeProvider clock = new();
        CapturingLogger<ResetPassword.Handler> logger = new();
        IUserEmailStore<ApplicationUser> store = Substitute.For<IUserEmailStore<ApplicationUser>>();
        store
            .FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ApplicationUser
            {
                Id = Guid.NewGuid(),
                Email = "frodo@shire.me",
                DeletionScheduledAt = clock.GetUtcNow()
            });
        PasswordResetService passwordResetService = new(
            TestUserManager.Create(store, Substitute.For<IUserTwoFactorTokenProvider<ApplicationUser>>()),
            Substitute.For<IUserSessionRevoker>(),
            new ResponseTimeFloor(clock),
            clock);
        ResetPassword.Handler sut = new(passwordResetService, new ResetPassword.CommandValidator(), logger);

        // Act
        Task<Result> handling = sut
            .Handle(new ResetPassword.Command("frodo@shire.me", "token", "NewPass99!"), CancellationToken.None)
            .AsTask();
        bool answeredBeforeTheFloor = handling.IsCompleted;
        int[] loggedBeforeTheFloor = logger.Entries.Select(entry => entry.EventId).ToArray();
        clock.Advance(ResponseTimeFloors.AccountLookup);
        await handling.WaitAsync(CompletionTimeout);

        // Assert
        answeredBeforeTheFloor.ShouldBeFalse();
        loggedBeforeTheFloor.ShouldBe([EventIds.ResetPasswordDeletionScheduled]);
    }
}
