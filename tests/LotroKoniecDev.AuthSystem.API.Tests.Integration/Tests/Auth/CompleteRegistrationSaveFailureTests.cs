using System.Data.Common;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// A "finish registration" whose save fails. Only a real duplicate may come back as a taken address or
/// username. A passing database error has to reach the execution strategy, which replays the work, and any
/// other error must not be dressed up as a taken value (#845).
/// </summary>
public sealed class CompleteRegistrationSaveFailureTests : EndpointsTestBase
{
    private const string AddressTaken = "Auth.UserAlreadyExistsByEmail";
    private const string UsernameTaken = "Auth.UserAlreadyExistsByUsername";

    /// <summary>
    /// One write for each save in the registration: the account and its role.
    /// </summary>
    [Theory]
    [InlineData("Users")]
    [InlineData("UserRoles")]
    public async Task Complete_ShouldCreateTheWholeAccount_WhenATransientFailureHitsAWrite(string table)
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        Factory.DbCommandFailures.FailNext(command => IsInsertInto(command, table), CreateTransientFailure);

        // Act
        Result result = await CompleteAsync(Factory.Services, account);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        Factory.DbCommandFailures.FailuresInjected.ShouldBe(1);

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        ApplicationUser user = (await userManager.FindByEmailAsync(account.Email)).ShouldNotBeNull();
        (await userManager.IsInRoleAsync(user, AuthConstants.Roles.Translator)).ShouldBeTrue();
    }

    /// <summary>
    /// The commit landed and only its answer was lost, so the replay meets its own account. "The address has
    /// an account" sends the person to the sign-in page, where the account works.
    /// </summary>
    [Fact]
    public async Task Complete_ShouldSayTheAddressHasAnAccountAndKeepIt_WhenTheAnswerOfTheCommitIsLost()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        Factory.DbCommitFailures.FailNextCommitAfterItLands(
            eventData => eventData.Context is AuthDbContext db
                         && db.ChangeTracker.Entries<ApplicationUser>().Any(entry => entry.Entity.Email == account.Email),
            CreateTransientFailure);

        // Act
        Result result = await CompleteAsync(Factory.Services, account);

        // Assert
        Factory.DbCommitFailures.FailuresInjected.ShouldBe(1);
        result.Error.Code.ShouldBe(AddressTaken);
        (await GetAccessTokenAsync(account.Email, account.Password)).ShouldNotBeNullOrWhiteSpace();
    }

    /// <summary>
    /// A permanent error is an outage from the caller's side, so it goes up and becomes a 500. A unique
    /// violation on an index the handler cannot place is not proof that a value is taken either.
    /// </summary>
    [Theory]
    [InlineData(PostgresErrorCodes.NotNullViolation, null)]
    [InlineData(PostgresErrorCodes.UniqueViolation, "IX_NotAUsersIndex")]
    public async Task Complete_ShouldThrowAndCreateNoAccount_WhenAWriteFailsForAnotherReason(
        string sqlState,
        string? constraintName)
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        Factory.DbCommandFailures.FailNext(
            command => IsInsertInto(command, "Users"),
            () => new PostgresException(
                "simulated permanent failure", "ERROR", "ERROR", sqlState, constraintName: constraintName));

        // Act
        await Should.ThrowAsync<DbUpdateException>(() => CompleteAsync(Factory.Services, account));

        // Assert
        Factory.DbCommandFailures.FailuresInjected.ShouldBe(1);
        (await AccountExistsOnAsync(account.Email)).ShouldBeFalse();
    }

    /// <summary>
    /// Identity answers a lost update with a failure instead of an exception. Without a rollback the person
    /// would have an account that may do nothing, and a used link.
    /// </summary>
    [Fact]
    public async Task Complete_ShouldFailAndCreateNoAccount_WhenTheRoleIsNotSaved()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        Factory.DbCommandFailures.FailNext(
            command => IsInsertInto(command, "UserRoles"),
            () => new DbUpdateConcurrencyException("simulated lost update"));

        // Act
        Result result = await CompleteAsync(Factory.Services, account);

        // Assert
        Factory.DbCommandFailures.FailuresInjected.ShouldBe(1);
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.RegistrationFailed");
        (await AccountExistsOnAsync(account.Email)).ShouldBeFalse();
    }

    /// <summary>
    /// Both requests pass every check before either writes, so a unique index decides. Whatever index
    /// reports first, a taken address wins: the sender of one link twice must not read that the name of the
    /// account it just made is taken (#1877). Two links that differ only in letter case are the case where
    /// the username index reports first.
    /// </summary>
    [Theory]
    [InlineData(Clash.Email, AddressTaken)]
    [InlineData(Clash.EmailInOtherCase, AddressTaken)]
    [InlineData(Clash.EmailAndUsername, AddressTaken)]
    [InlineData(Clash.EmailInOtherCaseAndUsername, AddressTaken)]
    [InlineData(Clash.Username, UsernameTaken)]
    [InlineData(Clash.UsernameInOtherCase, UsernameTaken)]
    public async Task Complete_ShouldNameTheValueThatIsTaken_WhenAnotherRegistrationCommitsItJustBeforeTheInsert(
        Clash clash,
        string expectedErrorCode)
    {
        // Arrange: the competitor goes through the group's main host, whose contexts do not carry this
        // interceptor, so it finishes normally while our request waits in front of its insert
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        TestAccount competitor = CompetitorFor(clash, account);
        CompetitorCommitsFirstInterceptor interceptor = new(
            command => IsTheAccountInsert(command, account.Email),
            () => UserFactory.RegisterAsync(ApiClient, competitor));
        await using WebApplicationFactory<Program> host = CreateHostWith(interceptor);

        // Act
        Result result = await CompleteAsync(host.Services, account);

        // Assert
        interceptor.HasRaced.ShouldBeTrue();
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(expectedErrorCode);
    }

    /// <summary>
    /// Identity looks the address up again inside <c>CreateAsync</c>. A registration that commits in between
    /// makes it refuse, and no insert may be sent: an insert would mean the unique index settled the race,
    /// which the test above covers. With both values taken, Identity reports the username first.
    /// </summary>
    [Theory]
    [InlineData(Clash.Email, AddressTaken)]
    [InlineData(Clash.EmailAndUsername, AddressTaken)]
    [InlineData(Clash.Username, UsernameTaken)]
    public async Task Complete_ShouldNameTheValueThatIsTaken_WhenIdentitysOwnCheckFindsItJustTaken(
        Clash clash,
        string expectedErrorCode)
    {
        // Arrange: the competitor commits while our request waits in front of Identity's first lookup
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        TestAccount competitor = CompetitorFor(clash, account);
        MatchingCommandCounter accountInserts = new(command => IsTheAccountInsert(command, account.Email));
        CompetitorCommitsFirstInterceptor interceptor = new(
            command => IsLookupOf(command, "NormalizedUserName", account.Username),
            () => UserFactory.RegisterAsync(ApiClient, competitor));
        await using WebApplicationFactory<Program> host = CreateHostWith(interceptor, accountInserts);

        // Act
        Result result = await CompleteAsync(host.Services, account);

        // Assert
        interceptor.HasRaced.ShouldBeTrue();
        accountInserts.Count.ShouldBe(0);
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(expectedErrorCode);
    }

    /// <summary>
    /// The address becomes reserved after the link was checked, and the username is taken in the same moment
    /// (#905). Identity then refuses both at once, and the reservation must win.
    /// </summary>
    [Fact]
    public async Task Complete_ShouldSayTheAddressIsTakenAndCreateNothing_WhenItIsReservedAfterTheLinkWasChecked()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        (TestAccount holder, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        CompetitorCommitsFirstInterceptor interceptor = new(
            command => IsLookupOf(command, "NormalizedUserName", account.Username),
            async () =>
            {
                await UserFactory.RegisterAsync(ApiClient, CompetitorFor(Clash.Username, account));
                await AccountStateFactory.ReserveAddressAsync(Factory.Services, holder.Email, account.Email);
            });
        await using WebApplicationFactory<Program> host = CreateHostWith(interceptor);

        // Act
        Result result = await CompleteAsync(host.Services, account);

        // Assert
        interceptor.HasRaced.ShouldBeTrue();
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(AddressTaken);
        (await AccountExistsOnAsync(account.Email)).ShouldBeFalse();
    }

    /// <summary>
    /// A double click causes this every day, so it is no warning (#977).
    /// </summary>
    [Theory]
    [InlineData("insert")]
    [InlineData("Identity's own check")]
    public async Task Complete_ShouldLogTheLostRaceAsInformation_WhereverItIsLost(string lostAt)
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        CompetitorCommitsFirstInterceptor interceptor = new(
            command => lostAt is "insert"
                ? IsTheAccountInsert(command, account.Email)
                : IsLookupOf(command, "NormalizedUserName", account.Username),
            () => UserFactory.RegisterAsync(ApiClient, account));
        using CapturingLoggerFactory log = new();
        await using WebApplicationFactory<Program> host = CreateHostWith(log, interceptor);

        // Act
        await CompleteAsync(host.Services, account);

        // Assert
        CapturingLoggerFactory.LogEntry entry = log.Entries
            .Where(entry => entry.EventId.Id == EventIds.RegisterConcurrentRace)
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldNotContain(account.Email);
    }

    /// <summary>
    /// The operator's only sign of this refusal: the person reads the same answer as for a taken address.
    /// </summary>
    [Fact]
    public async Task Complete_ShouldLogTheReservedAddressAsInformation_WhenItIsReservedAfterTheLinkWasChecked()
    {
        // Arrange
        TestAccount account = UserFactory.GenerateRandomAccount(Faker);
        (TestAccount holder, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        CompetitorCommitsFirstInterceptor interceptor = new(
            command => IsLookupOf(command, "NormalizedUserName", account.Username),
            () => AccountStateFactory.ReserveAddressAsync(Factory.Services, holder.Email, account.Email));
        using CapturingLoggerFactory log = new();
        await using WebApplicationFactory<Program> host = CreateHostWith(log, interceptor);

        // Act
        await CompleteAsync(host.Services, account);

        // Assert
        CapturingLoggerFactory.LogEntry entry = log.Entries
            .Where(entry => entry.EventId.Id == EventIds.RegisterReservedAddressRefused)
            .ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldNotContain(account.Email);
    }

    public enum Clash
    {
        Email,
        EmailInOtherCase,
        EmailAndUsername,
        EmailInOtherCaseAndUsername,
        Username,
        UsernameInOtherCase
    }

    public CompleteRegistrationSaveFailureTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    private TestAccount CompetitorFor(Clash clash, TestAccount account)
    {
        TestAccount stranger = UserFactory.GenerateRandomAccount(Faker);

        return clash switch
        {
            Clash.Email => stranger with { Email = account.Email },
            Clash.EmailInOtherCase => stranger with { Email = account.Email.ToUpperInvariant() },
            Clash.EmailAndUsername => account,
            Clash.EmailInOtherCaseAndUsername => account with { Email = account.Email.ToUpperInvariant() },
            Clash.Username => stranger with { Username = account.Username },
            Clash.UsernameInOtherCase => stranger with { Username = account.Username.ToUpperInvariant() },
            _ => throw new ArgumentOutOfRangeException(nameof(clash), clash, null)
        };
    }

    private WebApplicationFactory<Program> CreateHostWith(CapturingLoggerFactory log, IInterceptor interceptor) =>
        CreateHostWith(interceptor).WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services => services.AddSingleton<ILoggerFactory>(log)));

    private WebApplicationFactory<Program> CreateHostWith(params IInterceptor[] interceptors) =>
        Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                // A second relay on this database could take a row another test waits for.
                AuthSystemApiFactory.RemoveHostedService<OutboxRelay>(services);
                services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(interceptors));
            }));

    private static async Task<Result> CompleteAsync(IServiceProvider services, TestAccount account)
    {
        await using AsyncServiceScope scope = services.CreateAsyncScope();
        string token = scope.ServiceProvider.GetRequiredService<RegistrationLinkTokens>()
            .Create(account.Email, DateTimeOffset.UtcNow);

        return await scope.ServiceProvider
            .GetRequiredService<ICommandHandler<CompleteRegistration.Command, Result>>()
            .Handle(new CompleteRegistration.Command(token, account.Username, account.Password), CancellationToken.None);
    }

    private async Task<bool> AccountExistsOnAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.Users.AsNoTracking().AnyAsync(user => user.NormalizedEmail == email.ToUpperInvariant());
    }

    /// <summary>
    /// Matches the insert itself. A batch that only mentions the table, such as the role save that also
    /// updates the account row, does not count.
    /// </summary>
    private static bool IsInsertInto(DbCommand command, string table) =>
        command.CommandText.Contains($"INSERT INTO {DatabaseSchemas.Auth}.\"{table}\"", StringComparison.Ordinal);

    private static bool IsTheAccountInsert(DbCommand command, string email) =>
        IsInsertInto(command, "Users")
        && command.Parameters.Cast<DbParameter>()
            .Any(parameter => parameter.Value is string value
                              && string.Equals(value, email, StringComparison.Ordinal));

    /// <summary>
    /// Only a SELECT counts: the role save's UPDATE carries the same column and value.
    /// </summary>
    private static bool IsLookupOf(DbCommand command, string column, string value) =>
        command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.Ordinal)
        && command.CommandText.Contains($"\"{column}\" = ", StringComparison.Ordinal)
        && command.Parameters.Cast<DbParameter>()
            .Any(parameter => parameter.Value is string text
                              && string.Equals(text, value, StringComparison.OrdinalIgnoreCase));

    private static NpgsqlException CreateTransientFailure() =>
        new("The operation has timed out", new TimeoutException());

    /// <summary>
    /// Holds one chosen command until a competing registration has committed, the only race this suite
    /// cannot reach otherwise.
    /// </summary>
    private sealed class CompetitorCommitsFirstInterceptor : DbCommandInterceptor
    {
        private readonly Func<DbCommand, bool> _holdsBefore;
        private readonly Func<Task> _letTheCompetitorCommit;
        private int _raced;

        public bool HasRaced { get; private set; }

        public override async ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (_holdsBefore(command) && Interlocked.CompareExchange(ref _raced, 1, 0) == 0)
            {
                await _letTheCompetitorCommit();
                HasRaced = true;
            }

            return await base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public CompetitorCommitsFirstInterceptor(
            Func<DbCommand, bool> holdsBefore,
            Func<Task> letTheCompetitorCommit)
        {
            _holdsBefore = holdsBefore;
            _letTheCompetitorCommit = letTheCompetitorCommit;
        }
    }

    /// <summary>
    /// Counts the commands that match, to tell which check refused a registration when the answer is the
    /// same for both.
    /// </summary>
    private sealed class MatchingCommandCounter : DbCommandInterceptor
    {
        private readonly Func<DbCommand, bool> _matches;
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (_matches(command))
            {
                Interlocked.Increment(ref _count);
            }

            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public MatchingCommandCounter(Func<DbCommand, bool> matches)
        {
            _matches = matches;
        }
    }
}
