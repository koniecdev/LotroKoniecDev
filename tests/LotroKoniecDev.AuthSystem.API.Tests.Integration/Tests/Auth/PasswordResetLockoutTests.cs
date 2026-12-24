using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// Five wrong passwords lock an account for five minutes. A successful reset ends that lock on both reset
/// paths (#1661), and it ends no other lock that shares the same column (ADR-0053).
/// </summary>
public sealed partial class PasswordResetLockoutTests : EndpointsTestBase
{
    private const string CurrentPassword = "TestPass1!";
    private const string WrongPassword = "WrongPass1!";
    private const string NewPassword = "NewPass99!";
    private const string BreachedPassword = "Password1!";
    private const string WeakPassword = "abc";
    private const string DeadToken = "not-a-real-token";

    private const int WrongPasswordsThatLock = 5;

    [Theory]
    [InlineData(ResetPath.Api)]
    [InlineData(ResetPath.Page)]
    public async Task Reset_ShouldLetTheNewPasswordInOnTheLoginPage_WhenWrongPasswordsHadLockedTheAccount(ResetPath path)
    {
        // Arrange
        (string email, _) = await RegisterAsync();
        await LockOnTheLoginPageAsync(email);
        (await ResetAsync(path, email, await CreateResetTokenAsync(email), NewPassword)).Succeeded.ShouldBeTrue();

        // Act
        FormOutcome signIn = await SignInOnTheLoginPageAsync(email, NewPassword);

        // Assert
        signIn.Succeeded.ShouldBeTrue();
    }

    [Theory]
    [InlineData(ResetPath.Api)]
    [InlineData(ResetPath.Page)]
    public async Task Reset_ShouldLetTheNewPasswordInThroughThePasswordGrant_WhenWrongPasswordsHadLockedTheAccount(
        ResetPath path)
    {
        // Arrange
        (string email, _) = await RegisterAsync();
        await LockWithWrongPasswordsAsync(email);
        (await ResetAsync(path, email, await CreateResetTokenAsync(email), NewPassword)).Succeeded.ShouldBeTrue();

        // Act
        using HttpResponseMessage response = await RequestPasswordGrantAsync(email, NewPassword);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(ResetPath.Api)]
    [InlineData(ResetPath.Page)]
    public async Task Reset_ShouldStartTheCountOfWrongPasswordsAgain_WhenTheAccountWasNotLockedYet(ResetPath path)
    {
        // Arrange: without the zero, the first wrong password after the reset would be the fifth one
        (string email, _) = await RegisterAsync();
        await SendWrongPasswordsAsync(email, WrongPasswordsThatLock - 1);
        (await ResetAsync(path, email, await CreateResetTokenAsync(email), NewPassword)).Succeeded.ShouldBeTrue();
        await SendWrongPasswordsAsync(email, WrongPasswordsThatLock - 1);

        // Act
        using HttpResponseMessage response = await RequestPasswordGrantAsync(email, NewPassword);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// A weak password has no API row: the API refuses it before it loads the account.
    /// </summary>
    [Theory]
    [InlineData(ResetPath.Api, Refusal.DeadToken, "Auth.InvalidPasswordResetToken")]
    [InlineData(ResetPath.Api, Refusal.BreachedPassword, "Auth.PasswordFoundInBreaches")]
    [InlineData(ResetPath.Page, Refusal.DeadToken, "Link resetu wygasł lub jest nieprawidłowy")]
    [InlineData(ResetPath.Page, Refusal.BreachedPassword, "To hasło pojawiło się w wyciekach danych, wybierz inne.")]
    [InlineData(ResetPath.Page, Refusal.WeakPassword, "Hasło musi mieć co najmniej 8 znaków.")]
    public async Task RefusedReset_ShouldLeaveTheLockAsItWas_WhenWrongPasswordsHadLockedTheAccount(
        ResetPath path, Refusal refusal, string expectedAnswer)
    {
        // Arrange
        (string email, _) = await RegisterAsync();
        await LockWithWrongPasswordsAsync(email);
        DateTimeOffset? lockoutEnd = (await GetUserAsync(email)).LockoutEnd;

        // Act
        FormOutcome outcome = await SendARefusedResetAsync(path, email, refusal);

        // Assert
        outcome.Body.ShouldContain(expectedAnswer);
        (await GetUserAsync(email)).LockoutEnd.ShouldBe(lockoutEnd);
    }

    /// <summary>
    /// The account is not locked here, because Identity sets the count to zero in the save that locks it.
    /// </summary>
    [Theory]
    [InlineData(ResetPath.Api, Refusal.DeadToken, "Auth.InvalidPasswordResetToken")]
    [InlineData(ResetPath.Api, Refusal.BreachedPassword, "Auth.PasswordFoundInBreaches")]
    [InlineData(ResetPath.Page, Refusal.DeadToken, "Link resetu wygasł lub jest nieprawidłowy")]
    [InlineData(ResetPath.Page, Refusal.BreachedPassword, "To hasło pojawiło się w wyciekach danych, wybierz inne.")]
    [InlineData(ResetPath.Page, Refusal.WeakPassword, "Hasło musi mieć co najmniej 8 znaków.")]
    public async Task RefusedReset_ShouldLeaveTheCountOfWrongPasswordsAsItWas(
        ResetPath path, Refusal refusal, string expectedAnswer)
    {
        // Arrange
        (string email, _) = await RegisterAsync();
        await SendWrongPasswordsAsync(email, WrongPasswordsThatLock - 1);

        // Act
        FormOutcome outcome = await SendARefusedResetAsync(path, email, refusal);

        // Assert
        outcome.Body.ShouldContain(expectedAnswer);
        (await GetUserAsync(email)).AccessFailedCount.ShouldBe(WrongPasswordsThatLock - 1);
    }

    [Theory]
    [InlineData(ResetPath.Api, "infinity")]
    [InlineData(ResetPath.Api, "2999-01-01T00:00:00Z")]
    [InlineData(ResetPath.Page, "infinity")]
    [InlineData(ResetPath.Page, "2999-01-01T00:00:00Z")]
    public async Task Reset_ShouldSetThePasswordButKeepTheFreeze_WhenAnOperatorFrozeTheAccount(
        ResetPath path, string freezeEnd)
    {
        // Arrange: the freeze ends every reset link sent before it, so the token comes after it
        (string email, Guid userId) = await RegisterAsync();
        await FreezeAsync(userId, freezeEnd);
        ApplicationUser frozen = await GetUserAsync(email);
        string resetToken = await CreateResetTokenAsync(email);

        // Act
        FormOutcome outcome = await ResetAsync(path, email, resetToken, NewPassword);

        // Assert
        outcome.Succeeded.ShouldBeTrue();
        ApplicationUser user = await GetUserAsync(email);
        user.PasswordHash.ShouldNotBe(frozen.PasswordHash);
        user.LockoutEnd.ShouldBe(frozen.LockoutEnd);
    }

    [Theory]
    [InlineData(ResetPath.Api)]
    [InlineData(ResetPath.Page)]
    public async Task Reset_ShouldNotLetTheNewPasswordIn_WhenAnOperatorFrozeTheAccount(ResetPath path)
    {
        // Arrange
        (string email, Guid userId) = await RegisterAsync();
        await FreezeAsync(userId, "infinity");
        (await ResetAsync(path, email, await CreateResetTokenAsync(email), NewPassword)).Succeeded.ShouldBeTrue();

        // Act
        FormOutcome signIn = await SignInOnTheLoginPageAsync(email, NewPassword);

        // Assert
        signIn.Body.ShouldContain("Nieprawidłowy e-mail lub hasło.");
    }

    /// <summary>
    /// Ten minutes is twice the wrong-password lock, so no number of wrong passwords can lock for that long.
    /// </summary>
    [Theory]
    [InlineData(ResetPath.Api)]
    [InlineData(ResetPath.Page)]
    public async Task Reset_ShouldKeepTheFreeze_WhenItEndsSoonAfterAWrongPasswordLockWould(ResetPath path)
    {
        // Arrange: the freeze ends every reset link sent before it, so the token comes after it
        (string email, Guid userId) = await RegisterAsync();
        await FreezeAsync(userId, DateTimeOffset.UtcNow.AddMinutes(10).ToString("O", CultureInfo.InvariantCulture));
        DateTimeOffset? lockoutEnd = (await GetUserAsync(email)).LockoutEnd;
        string resetToken = await CreateResetTokenAsync(email);

        // Act
        FormOutcome outcome = await ResetAsync(path, email, resetToken, NewPassword);

        // Assert
        outcome.Succeeded.ShouldBeTrue();
        (await GetUserAsync(email)).LockoutEnd.ShouldBe(lockoutEnd);
    }

    /// <summary>
    /// The scope already tracks the account, so the handler works on the row from before the freeze, like a
    /// request that read it a moment earlier. Its save writes the whole row.
    /// </summary>
    [Fact]
    public async Task Reset_ShouldFailAndKeepTheFreeze_WhenItReadTheAccountBeforeTheFreeze()
    {
        // Arrange
        (string email, Guid userId) = await RegisterAsync();
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser readBeforeTheFreeze = (await userManager.FindByEmailAsync(email))!;
        string? passwordHash = readBeforeTheFreeze.PasswordHash;
        string resetToken = await userManager.GeneratePasswordResetTokenAsync(readBeforeTheFreeze);
        await FreezeAsync(userId, "infinity");
        ICommandHandler<ResetPassword.Command, Result> handler =
            scope.ServiceProvider.GetRequiredService<ICommandHandler<ResetPassword.Command, Result>>();

        // Act
        Result result = await handler.Handle(
            new ResetPassword.Command(email, resetToken, NewPassword), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        ApplicationUser user = await GetUserAsync(email);
        user.LockoutEnd.ShouldBe(DateTimeOffset.MaxValue);
        user.PasswordHash.ShouldBe(passwordHash);
    }

    public PasswordResetLockoutTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    private async Task<(string Email, Guid UserId)> RegisterAsync()
    {
        (RegisterRequest request, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, AccountConfirmationEmailSpy, CurrentPassword);

        return (request.Email, (await GetUserAsync(request.Email)).Id);
    }

    private async Task LockWithWrongPasswordsAsync(string email)
    {
        await SendWrongPasswordsAsync(email, WrongPasswordsThatLock);
        await EnsureLockedAsync(email);
    }

    private async Task LockOnTheLoginPageAsync(string email)
    {
        for (int attempt = 0; attempt < WrongPasswordsThatLock; attempt++)
        {
            await SignInOnTheLoginPageAsync(email, WrongPassword);
        }

        await EnsureLockedAsync(email);
    }

    private async Task EnsureLockedAsync(string email)
    {
        if ((await GetUserAsync(email)).LockoutEnd is null)
        {
            throw new InvalidOperationException($"{WrongPasswordsThatLock} wrong passwords did not lock '{email}'.");
        }
    }

    private async Task SendWrongPasswordsAsync(string email, int count)
    {
        for (int attempt = 0; attempt < count; attempt++)
        {
            using HttpResponseMessage response = await RequestPasswordGrantAsync(email, WrongPassword);
            response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        }
    }

    /// <summary>
    /// The statement an operator runs by hand (docs/deployment/runbook.md, "Stop the damage"). Keep the two
    /// in step.
    /// </summary>
    private async Task FreezeAsync(Guid userId, string freezeEnd)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        int frozen = await db.Database.ExecuteSqlAsync(
            $"""
             UPDATE authsystem."Users"
             SET "LockoutEnabled" = true, "LockoutEnd" = {freezeEnd}::timestamptz,
                 "SecurityStamp" = gen_random_uuid()::text, "ConcurrencyStamp" = gen_random_uuid()::text
             WHERE "Id" = {userId}
             """);
        frozen.ShouldBe(1);
    }

    private async Task<string> CreateResetTokenAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        ApplicationUser user = (await userManager.FindByEmailAsync(email))!;

        return await userManager.GeneratePasswordResetTokenAsync(user);
    }

    private async Task<ApplicationUser> GetUserAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        return await db.Users.AsNoTracking().SingleAsync(user => user.Email == email);
    }

    private async Task<FormOutcome> SendARefusedResetAsync(ResetPath path, string email, Refusal refusal)
    {
        Factory.PwnedPasswords.MarkBreached(BreachedPassword);
        string goodToken = await CreateResetTokenAsync(email);

        return refusal switch
        {
            Refusal.DeadToken => await ResetAsync(path, email, DeadToken, NewPassword),
            Refusal.BreachedPassword => await ResetAsync(path, email, goodToken, BreachedPassword),
            Refusal.WeakPassword => await ResetAsync(path, email, goodToken, WeakPassword),
            _ => throw new ArgumentOutOfRangeException(nameof(refusal), refusal, null)
        };
    }

    private async Task<FormOutcome> ResetAsync(ResetPath path, string email, string token, string newPassword)
    {
        if (path is ResetPath.Api)
        {
            using HttpResponseMessage apiResponse = await ApiClient.Http.PostAsJsonAsync(
                new Uri("auth/reset-password", UriKind.Relative),
                new ResetPasswordRequest(email, token, newPassword));

            return new FormOutcome(
                apiResponse.StatusCode is HttpStatusCode.OK, await apiResponse.Content.ReadAsStringAsync());
        }

        using HttpResponseMessage pageResponse = await PostToPageAsync("/Account/ResetPassword", new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Token"] = token,
            ["NewPassword"] = newPassword,
            ["ConfirmPassword"] = newPassword
        });

        return new FormOutcome(
            pageResponse.StatusCode is HttpStatusCode.Redirect, await pageResponse.Content.ReadAsStringAsync());
    }

    private async Task<FormOutcome> SignInOnTheLoginPageAsync(string email, string password)
    {
        using HttpResponseMessage response = await PostToPageAsync("/Account/Login", new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = password
        });

        return new FormOutcome(
            response.StatusCode is HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// One client for the GET and the POST, so the antiforgery cookie carries over, and it does not follow
    /// redirects, because a redirect is the page's answer to a success.
    /// </summary>
    private async Task<HttpResponseMessage> PostToPageAsync(string page, Dictionary<string, string> formFields)
    {
        using HttpClient browser = Factory.CreateClient(
            new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        using HttpResponseMessage form = await browser.GetAsync(new Uri(page, UriKind.Relative));
        form.StatusCode.ShouldBe(HttpStatusCode.OK);

        Match antiForgeryToken = AntiForgeryTokenRegex().Match(await form.Content.ReadAsStringAsync());
        antiForgeryToken.Success.ShouldBeTrue();
        formFields["__RequestVerificationToken"] = antiForgeryToken.Groups[1].Value;

        using FormUrlEncodedContent content = new(formFields);
        return await browser.PostAsync(new Uri(page, UriKind.Relative), content);
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();

    public enum ResetPath
    {
        Api,
        Page
    }

    public enum Refusal
    {
        DeadToken,
        BreachedPassword,
        WeakPassword
    }

    private sealed record FormOutcome(bool Succeeded, string Body);
}
