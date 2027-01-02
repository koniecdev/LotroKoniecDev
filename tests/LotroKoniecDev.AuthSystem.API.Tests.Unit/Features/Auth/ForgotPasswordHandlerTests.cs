using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.SharedKernel.Monads;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Features.Auth;

public sealed class ForgotPasswordHandlerTests
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Only a real account causes this line, so writing it after the floor would show in the time of the
    /// answer (ADR-0059).
    /// </summary>
    [Fact]
    public async Task Handle_ShouldWriteItsLogLineBeforeTheFloorEnds_WhenTheSendBudgetIsSpent()
    {
        // Arrange: a substituted throttle refuses every permit, so nothing is saved
        FakeTimeProvider clock = new();
        CapturingLogger<ForgotPassword.Handler> logger = new();
        IUserEmailStore<ApplicationUser> store = Substitute.For<IUserEmailStore<ApplicationUser>>();
        store
            .FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ApplicationUser { Id = Guid.NewGuid(), Email = "frodo@shire.me" });
        await using AuthDbContext db = new(new DbContextOptionsBuilder<AuthDbContext>().UseNpgsql().Options);
        PasswordResetRequestService passwordResetRequestService = new(
            TestUserManager.Create(store, Substitute.For<IUserTwoFactorTokenProvider<ApplicationUser>>()),
            db,
            new OutboxWriter(db, clock),
            Substitute.For<IPasswordResetRequestThrottle>(),
            new ResponseTimeFloor(clock));
        ForgotPassword.Handler sut = new(passwordResetRequestService, new ForgotPassword.CommandValidator(), logger);

        // Act
        Task<Result> handling = sut
            .Handle(new ForgotPassword.Command("frodo@shire.me"), CancellationToken.None)
            .AsTask();
        bool answeredBeforeTheFloor = handling.IsCompleted;
        int[] loggedBeforeTheFloor = logger.Entries.Select(entry => entry.EventId).ToArray();
        clock.Advance(ResponseTimeFloors.AccountLookup);
        await handling.WaitAsync(CompletionTimeout);

        // Assert
        answeredBeforeTheFloor.ShouldBeFalse();
        loggedBeforeTheFloor.ShouldBe([EventIds.PasswordResetRequestThrottled]);
    }
}
