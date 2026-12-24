using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Domain;

public sealed class ApplicationUserTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan LockTime = TimeSpan.FromMinutes(5);

    public static TheoryData<DateTimeOffset?> EveryKindOfLock { get; } =
    [
        null,
        Now.AddMinutes(-1),
        Now + LockTime,
        DateTimeOffset.MaxValue
    ];

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(300)]
    public void EndWrongPasswordLock_ShouldLiftTheLock_WhenItEndsWithinTheLockTime(int secondsFromNow)
    {
        ApplicationUser sut = new() { LockoutEnd = Now.AddSeconds(secondsFromNow) };

        sut.EndWrongPasswordLock(Now, LockTime);

        sut.LockoutEnd.ShouldBeNull();
    }

    /// <summary>
    /// PostgreSQL keeps microseconds, so one microsecond is the closest a longer lock can be.
    /// </summary>
    [Fact]
    public void EndWrongPasswordLock_ShouldKeepTheLock_WhenItEndsJustAfterTheLockTime()
    {
        DateTimeOffset lockoutEnd = Now + LockTime + TimeSpan.FromMicroseconds(1);
        ApplicationUser sut = new() { LockoutEnd = lockoutEnd };

        sut.EndWrongPasswordLock(Now, LockTime);

        sut.LockoutEnd.ShouldBe(lockoutEnd);
    }

    /// <summary>
    /// Npgsql reads the <c>infinity</c> of an operator's freeze as this value.
    /// </summary>
    [Fact]
    public void EndWrongPasswordLock_ShouldKeepTheLock_WhenItNeverEnds()
    {
        ApplicationUser sut = new() { LockoutEnd = DateTimeOffset.MaxValue };

        sut.EndWrongPasswordLock(Now, LockTime);

        sut.LockoutEnd.ShouldBe(DateTimeOffset.MaxValue);
    }

    [Fact]
    public void EndWrongPasswordLock_ShouldLeaveTheAccountUnlocked_WhenThereIsNoLock()
    {
        ApplicationUser sut = new() { LockoutEnd = null };

        sut.EndWrongPasswordLock(Now, LockTime);

        sut.LockoutEnd.ShouldBeNull();
    }

    [Theory]
    [MemberData(nameof(EveryKindOfLock))]
    public void EndWrongPasswordLock_ShouldSetTheCountOfWrongPasswordsToZero(DateTimeOffset? lockoutEnd)
    {
        ApplicationUser sut = new() { LockoutEnd = lockoutEnd, AccessFailedCount = 4 };

        sut.EndWrongPasswordLock(Now, LockTime);

        sut.AccessFailedCount.ShouldBe(0);
    }
}
