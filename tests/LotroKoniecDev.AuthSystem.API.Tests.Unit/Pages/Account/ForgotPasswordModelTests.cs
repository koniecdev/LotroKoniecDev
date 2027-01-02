using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Pages.Account;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Pages.Account;

public sealed class ForgotPasswordModelTests
{
    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// Only a real account causes these lines, so writing them after the floor would show in the time of the
    /// answer (ADR-0059).
    /// </summary>
    [Theory]
    [InlineData(true, EventIds.PasswordResetRequestQueued)]
    [InlineData(false, EventIds.PasswordResetRequestThrottled)]
    public async Task OnPostAsync_ShouldWriteItsLogLineBeforeTheFloorEnds_WhenTheAddressHasAnAccount(
        bool hasPermit, int expectedEventId)
    {
        // Arrange
        FakeTimeProvider clock = new();
        CapturingLogger<ForgotPasswordModel> logger = new();
        IUserEmailStore<ApplicationUser> store = Substitute.For<IUserEmailStore<ApplicationUser>>();
        store
            .FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ApplicationUser { Id = Guid.NewGuid(), Email = "frodo@shire.me" });
        IPasswordResetRequestThrottle throttle = Substitute.For<IPasswordResetRequestThrottle>();
        throttle.TryAcquire(Arg.Any<ApplicationUser>()).Returns(hasPermit);
        await using AuthDbContext db = new(new DbContextOptionsBuilder<AuthDbContext>()
            .UseNpgsql()
            .AddInterceptors(new SavesNowhereInterceptor())
            .Options);
        PasswordResetRequestService passwordResetRequestService = new(
            TestUserManager.Create(store, Substitute.For<IUserTwoFactorTokenProvider<ApplicationUser>>()),
            db,
            new OutboxWriter(db, clock),
            throttle,
            new ResponseTimeFloor(clock));
        ForgotPasswordModel sut = new(passwordResetRequestService, logger)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
            Email = "frodo@shire.me"
        };

        // Act
        Task<IActionResult> posting = sut.OnPostAsync();
        bool answeredBeforeTheFloor = posting.IsCompleted;
        int[] loggedBeforeTheFloor = logger.Entries.Select(entry => entry.EventId).ToArray();
        clock.Advance(ResponseTimeFloors.AccountLookup);
        await posting.WaitAsync(CompletionTimeout);

        // Assert
        answeredBeforeTheFloor.ShouldBeFalse();
        loggedBeforeTheFloor.ShouldBe([expectedEventId]);
    }

    /// <summary>
    /// Takes the outbox row without a connection.
    /// </summary>
    private sealed class SavesNowhereInterceptor : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
            => ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(1));
    }
}
