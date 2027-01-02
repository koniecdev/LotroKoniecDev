using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Account;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Password;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Identity;
using LotroKoniecDev.AuthSystem.Persistence.Outbox;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// The reservation that keeps an armed undo target out of everyone else's hands (#684). Without it, an
/// account on the address a change just freed would kill the owner's "to nie ja" link for good. Registration
/// has two doors to that address, the mailed link and the page behind it, and each asks for itself
/// (ADR-0093).
/// </summary>
public sealed partial class EmailChangeRevertReservationTests : EndpointsTestBase
{
    private const string Password = "TestPass1!";

    public EmailChangeRevertReservationTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    [Fact]
    public async Task Register_ShouldMailNoLinkAndCreateNoAccount_WhileTheFreedAddressIsAnArmedRevertTarget()
    {
        (TestAccount user, _, _) = await CompleteChangeAsync();

        RegistrationDoors doors = await TryToRegisterOnAsync(user.Email);

        doors.ShouldBe(RegistrationDoors.BothClosed);
        AccountConfirmationEmailSpy.RegistrationAttemptedNoticeCountTo(user.Email).ShouldBe(0);
        (await CountAccountsOnAsync(user.Email)).ShouldBe(0);
    }

    [Fact]
    public async Task RevertPage_Post_ShouldRestoreTheAddress_AfterASquatAttempt()
    {
        // The whole attack, end to end: the address moves, somebody tries to occupy the one it came
        // from, and the owner's undo still works.
        (TestAccount user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        (await TryToRegisterOnAsync(user.Email)).ShouldBe(RegistrationDoors.BothClosed);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));

        // The test client follows redirects, so the landing URL is what separates a real revert from
        // the failure rendering, which also answers 200.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.RequestMessage!.RequestUri!.ToString().ShouldContain("/Account/ResetPassword");

        ApplicationUser restored = await LoadUserByIdAsync(userId);
        restored.Email.ShouldBe(user.Email);
        restored.PasswordHash.ShouldBeNull();
    }

    [Fact]
    public async Task RevertPage_Post_ShouldReleaseTheReservation()
    {
        (TestAccount user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));

        // Nothing is armed any more, so the address is guarded by ordinary uniqueness again.
        ApplicationUser restored = await LoadUserByIdAsync(userId);
        restored.EmailChangeRevertTo.ShouldBeNull();
        restored.NormalizedEmailChangeRevertTo.ShouldBeNull();
        restored.EmailChangeRevertArmedAt.ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Register_ShouldMailNoLinkAndCreateNoAccount_WhateverCaseTheSquatterTypesTheAddressIn(bool upperCase)
    {
        // Both sides go through Identity's key normalizer, so a re-spelling is the same address. A
        // lookup that quietly degraded to a raw comparison would pass every other test in this file.
        (TestAccount user, _, _) = await CompleteChangeAsync();
        string respelled = upperCase ? user.Email.ToUpperInvariant() : MixCase(user.Email);

        (await TryToRegisterOnAsync(respelled)).ShouldBe(RegistrationDoors.BothClosed);
        (await CountAccountsOnAsync(user.Email)).ShouldBe(0);
    }

    [Fact]
    public async Task Register_ShouldSucceed_WhenTheAddressOnlyLooksLikeTheArmedOne()
    {
        // Identity only upper-cases, so a plus tag is another address. Only the send budgets fold the tag
        // (ADR-0057); the address and its reservation never do.
        (TestAccount user, _, _) = await CompleteChangeAsync();
        string tagged = user.Email.Replace("@", "+tag@", StringComparison.Ordinal);

        (await TryToRegisterOnAsync(tagged)).ShouldBe(RegistrationDoors.BothOpen);
    }

    [Fact]
    public async Task Register_ShouldSucceed_OnceTheArmingHasExpired()
    {
        // The reservation dies with the link it protects. An address is never blocked forever.
        (TestAccount user, _, Guid userId) = await CompleteChangeAsync();
        await BackdateArmingAsync(userId, TimeSpan.FromDays(15));

        (await TryToRegisterOnAsync(user.Email)).ShouldBe(RegistrationDoors.BothOpen);
    }

    [Theory]
    [InlineData(13, false)]
    [InlineData(14, true)]
    [InlineData(20, true)]
    public async Task Register_ShouldFollowTheTokenLifespan_AtTheBoundary(int armedDaysAgo, bool allowed)
    {
        // The window is the revert token's own 14 days, measured from the arming. Day 14 is already
        // out: the reservation may not outlive the link it protects.
        (TestAccount user, _, Guid userId) = await CompleteChangeAsync();
        await BackdateArmingAsync(userId, TimeSpan.FromDays(armedDaysAgo));

        (await TryToRegisterOnAsync(user.Email))
            .ShouldBe(allowed ? RegistrationDoors.BothOpen : RegistrationDoors.BothClosed);
    }

    [Fact]
    public async Task Register_ShouldSucceed_WhenTheArmingHasNoTimestamp()
    {
        // A row armed before #684 has no timestamp. It keeps its old behaviour instead of blocking the
        // address forever on a value nobody can date.
        (TestAccount user, _, Guid userId) = await CompleteChangeAsync();
        await ClearArmingTimestampAsync(userId);

        (await TryToRegisterOnAsync(user.Email)).ShouldBe(RegistrationDoors.BothOpen);
    }

    /// <summary>
    /// Only the warning to the requester's own address goes out: a reserved address has no account to tell,
    /// and a link there could never land (#860).
    /// </summary>
    [Fact]
    public async Task RequestEmailChange_ShouldSendNoLink_WhenTheAddressIsAnotherAccountsRevertTarget()
    {
        (TestAccount owner, string ownerNewEmail, _) = await CompleteChangeAsync();
        (TestAccount other, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);
        string accessToken = await GetAccessTokenAsync(other.Email, Password);

        HttpResponseMessage response = await RequestChangeAsync(accessToken, owner.Email);

        // The delivery is recorded only after every send, so no link can still be on its way when the
        // checks below run.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await WaitForChangeRequestsDeliveredAsync(owner.Email)).ShouldBe(1);

        EmailChangeEmailSpy.WarningsTo(other.Email).ShouldHaveSingleItem().TargetAddress.ShouldBe(owner.Email);
        EmailChangeEmailSpy.VerificationsTo(owner.Email).ShouldBeEmpty();
        EmailChangeEmailSpy.AddressTakenNoticeCountTo(owner.Email).ShouldBe(0);
        EmailChangeEmailSpy.AddressTakenNoticeCountTo(ownerNewEmail).ShouldBe(0);
    }

    [Fact]
    public async Task RequestEmailChange_ShouldBeAccepted_WhenTheAddressIsTheCallersOwnRevertTarget()
    {
        // Going back to where the chain started is the move this reservation exists to protect. It
        // must never be the move it blocks.
        (TestAccount user, string newEmail, _) = await CompleteChangeAsync();
        string accessToken = await GetAccessTokenAsync(newEmail, Password);

        HttpResponseMessage response = await RequestChangeAsync(accessToken, user.Email);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await WaitForChangeRequestsDeliveredAsync(user.Email)).ShouldBe(1);
        EmailChangeEmailSpy.VerificationsTo(user.Email).ShouldHaveSingleItem();
    }

    /// <summary>
    /// A stranger's requests to a reserved address spend its inbox's budget like any other (#860). The
    /// owner's move back through the form may then wait 15 minutes, but the undo link takes no budget and
    /// still works.
    /// </summary>
    [Fact]
    public async Task RequestEmailChange_ShouldSpendTheBudgetOfAReservedAddress_AndLeaveTheUndoLinkWorking()
    {
        (TestAccount owner, string newEmail, Guid ownerId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(owner.Email)!;
        (TestAccount stranger, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);
        string strangerToken = await GetAccessTokenAsync(stranger.Email, Password);

        for (int i = 0; i < AccountBudgets.EmailChangeRecipientPermitLimit; i++)
        {
            HttpResponseMessage accepted = await RequestChangeAsync(strangerToken, owner.Email);
            accepted.StatusCode.ShouldBe(HttpStatusCode.OK);
        }

        HttpResponseMessage refused = await RequestChangeAsync(strangerToken, owner.Email);

        HttpResponseMessage reverted = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(ownerId, owner.Email, newEmail, revertToken),
            RevertForm(ownerId, owner.Email, newEmail, revertToken));

        refused.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        reverted.RequestMessage!.RequestUri!.ToString().ShouldContain("/Account/ResetPassword");
        (await LoadUserByIdAsync(ownerId)).Email.ShouldBe(owner.Email);
        (await WaitForChangeRequestsDeliveredAsync(owner.Email))
            .ShouldBe(AccountBudgets.EmailChangeRecipientPermitLimit);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldRefuse_WhenTheAddressIsAnotherAccountsRevertTarget()
    {
        // Registration is not the only door onto a free address. A second account holding a confirm
        // link minted before the arming must not walk through this one either.
        (TestAccount owner, _, _) = await CompleteChangeAsync();
        (TestAccount other, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);
        Guid otherUserId = await UserIdOfAsync(other.Email);

        string confirmToken = await IssueConfirmTokenAsync(otherUserId, owner.Email);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(otherUserId, owner.Email, confirmToken),
            new Dictionary<string, string>
            {
                ["UserId"] = otherUserId.ToString(),
                ["Email"] = owner.Email,
                ["Token"] = confirmToken
            });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("Ten adres należy już do innego konta");
        (await LoadUserByIdAsync(otherUserId)).Email.ShouldBe(other.Email);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldLetTheAccountBackOntoItsOwnArmedAddress()
    {
        // The recovery path #684 protects. Exclude the caller's own row by mistake and the account could
        // never go home again.
        (TestAccount user, string newEmail, Guid userId) = await CompleteChangeAsync();

        await ChangeAndConfirmAsync(userId, newEmail, user.Email);

        (await LoadUserByIdAsync(userId)).Email.ShouldBe(user.Email);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldSettleTheChain_WhenTheAccountComesBackToTheArmedAddress()
    {
        // Coming home by changing back is as final as clicking the undo, so the row is disarmed. Left
        // armed, its timestamp would stay frozen at the first change while a later change still minted
        // a fresh 14-day link: a link outliving the reservation that keeps its address free (#684).
        (TestAccount user, string newEmail, Guid userId) = await CompleteChangeAsync();

        await ChangeAndConfirmAsync(userId, newEmail, user.Email);

        ApplicationUser settled = await LoadUserByIdAsync(userId);
        settled.EmailChangeRevertTo.ShouldBeNull();
        settled.NormalizedEmailChangeRevertTo.ShouldBeNull();
        settled.EmailChangeRevertArmedAt.ShouldBeNull();
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldReArmWithAFreshWindow_WhenTheAccountLeavesAgainAfterComingBack()
    {
        // The chain restarts from here, so the next change arms afresh and its reservation covers the
        // link it hands out.
        (TestAccount user, string newEmail, Guid userId) = await CompleteChangeAsync();
        DateTimeOffset firstArming = (await LoadUserByIdAsync(userId)).EmailChangeRevertArmedAt!.Value;

        await ChangeAndConfirmAsync(userId, newEmail, user.Email);

        // The row is settled by now, so this backdates a leftover timestamp, not a live arming. A branch
        // that re-used that timestamp fails the asserts below, and a fresh window passes them.
        await BackdateArmingAsync(userId, TimeSpan.FromDays(20));

        string thirdEmail = UserFactory.GenerateUniqueEmail(Faker);
        await ChangeAndConfirmAsync(userId, user.Email, thirdEmail);

        ApplicationUser reArmed = await LoadUserByIdAsync(userId);
        reArmed.EmailChangeRevertTo.ShouldBe(user.Email);
        reArmed.EmailChangeRevertArmedAt!.Value.ShouldBeGreaterThan(firstArming);

        // And the address the fresh link points at is reserved again.
        (await TryToRegisterOnAsync(user.Email)).ShouldBe(RegistrationDoors.BothClosed);
    }

    [Fact]
    public async Task ConfirmPage_Post_ShouldNotRefreshTheArming_WhenTheChainMovesAgain()
    {
        // A later change may not re-aim the undo target, and it may not extend its reservation
        // either: both would hand the attacker a longer hold on the owner's address.
        (_, string firstNewEmail, Guid userId) = await CompleteChangeAsync();
        DateTimeOffset? armedAtAfterFirstChange = (await LoadUserByIdAsync(userId)).EmailChangeRevertArmedAt;
        armedAtAfterFirstChange.ShouldNotBeNull();

        await ChangeAndConfirmAsync(userId, firstNewEmail, UserFactory.GenerateUniqueEmail(Faker));

        (await LoadUserByIdAsync(userId)).EmailChangeRevertArmedAt.ShouldBe(armedAtAfterFirstChange);
    }

    /// <summary>
    /// An account that changed its address long ago gets an undo link again (#1789), also when it moves back
    /// to the address it started from.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmPage_Post_ShouldSendAWorkingUndoLink_WhenTheEarlierUndoHasEnded(
        bool backToTheFirstAddress)
    {
        (TestAccount user, string secondEmail, Guid userId) = await CompleteChangeAsync();
        await BackdateArmingAsync(userId, TimeSpan.FromDays(15));
        string targetEmail = backToTheFirstAddress ? user.Email : UserFactory.GenerateUniqueEmail(Faker);

        await ChangeAndConfirmAsync(userId, secondEmail, targetEmail);

        SpyEmailChangeEmailSender.RevertOffer offer =
            EmailChangeEmailSpy.RevertOffersTo(secondEmail).ShouldHaveSingleItem();
        offer.TargetAddress.ShouldBe(targetEmail);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, secondEmail, targetEmail, offer.RevertToken),
            RevertForm(userId, secondEmail, targetEmail, offer.RevertToken));

        response.RequestMessage!.RequestUri!.ToString().ShouldContain("/Account/ResetPassword");
        ApplicationUser restored = await LoadUserByIdAsync(userId);
        restored.Email.ShouldBe(secondEmail);
        restored.PasswordHash.ShouldBeNull();
    }

    [Fact]
    public async Task RevertPage_Post_ShouldRefuseTheEndedUndosLink_WhenANewUndoIsArmed()
    {
        // The first token is minutes old here, as when its mail went out days after the change. The row now
        // points at the second address, so without a new stamp this link would move the account there.
        (TestAccount user, string secondEmail, Guid userId) = await CompleteChangeAsync();
        string endedUndoToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;
        await BackdateArmingAsync(userId, TimeSpan.FromDays(15));
        string thirdEmail = UserFactory.GenerateUniqueEmail(Faker);
        await ChangeAndConfirmAsync(userId, secondEmail, thirdEmail);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, secondEmail, endedUndoToken),
            RevertForm(userId, user.Email, secondEmail, endedUndoToken));

        (await response.Content.ReadAsStringAsync()).ShouldContain("Link wygasł lub jest nieprawidłowy");
        ApplicationUser untouched = await LoadUserByIdAsync(userId);
        untouched.Email.ShouldBe(thirdEmail);
        untouched.PasswordHash.ShouldNotBeNull();
        untouched.EmailChangeRevertTo.ShouldBe(secondEmail);
    }

    [Fact]
    public async Task EmailChange_ShouldPointTheMailsAtTheEarlierLink_WhileTheEarlierUndoWorks()
    {
        (_, string secondEmail, Guid userId) = await CompleteChangeAsync();
        DateTimeOffset armedAt = (await LoadUserByIdAsync(userId)).EmailChangeRevertArmedAt!.Value;
        string thirdEmail = UserFactory.GenerateUniqueEmail(Faker);

        await ChangeAndConfirmAsync(userId, secondEmail, thirdEmail);

        EmailChangeEmailSpy.WarningsTo(secondEmail).ShouldHaveSingleItem()
            .EarlierUndoEndsAt.ShouldBe(armedAt + TimeSpan.FromDays(14));
        EmailChangeEmailSpy.ChangedNoticesTo(thirdEmail).ShouldHaveSingleItem().UndoLinkSent.ShouldBeFalse();
    }

    [Fact]
    public async Task EmailChange_ShouldPromiseAndMentionANewLink_WhenTheEarlierUndoHasEnded()
    {
        (_, string secondEmail, Guid userId) = await CompleteChangeAsync();
        await BackdateArmingAsync(userId, TimeSpan.FromDays(15));
        string thirdEmail = UserFactory.GenerateUniqueEmail(Faker);

        await ChangeAndConfirmAsync(userId, secondEmail, thirdEmail);

        EmailChangeEmailSpy.WarningsTo(secondEmail).ShouldHaveSingleItem().EarlierUndoEndsAt.ShouldBeNull();
        EmailChangeEmailSpy.ChangedNoticesTo(thirdEmail).ShouldHaveSingleItem().UndoLinkSent.ShouldBeTrue();
    }

    /// <summary>
    /// The rule sits in a user validator, so a code path with no reservation check of its own still cannot
    /// move an account onto a reserved address (#905).
    /// </summary>
    [Fact]
    public async Task UserManagerUpdate_ShouldRefuseToMoveAnAccountOntoAnotherAccountsRevertTarget()
    {
        (TestAccount owner, _, _) = await CompleteChangeAsync();
        (TestAccount other, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);
        Guid otherUserId = await UserIdOfAsync(other.Email);

        IdentityResult result = await MoveWithUserManagerAsync(otherUserId, owner.Email);

        result.Errors.ShouldHaveSingleItem().Code.ShouldBe(EmailChangeRevertReservationValidator.ErrorCode);
        (await LoadUserByIdAsync(otherUserId)).Email.ShouldBe(other.Email);
    }

    /// <summary>
    /// Identity's uniqueness lookup must run before the reservation lookup. Then an address that its holder
    /// leaves and arms at the same moment is caught by one of the two, whatever the timing (ADR-0048 rule 4).
    /// No race test can hold a request between the two lookups in both orders, so the order is pinned here.
    /// </summary>
    [Fact]
    public async Task UserManager_ShouldRunTheReservationValidatorAfterIdentitysOwnValidator()
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        List<Type> validatorTypes = userManager.UserValidators.Select(validator => validator.GetType()).ToList();

        validatorTypes.ShouldContain(typeof(UserValidator<ApplicationUser>));
        validatorTypes.ShouldContain(typeof(EmailChangeRevertReservationValidator));
        validatorTypes.IndexOf(typeof(UserValidator<ApplicationUser>))
            .ShouldBeLessThan(validatorTypes.IndexOf(typeof(EmailChangeRevertReservationValidator)));
    }

    [Fact]
    public async Task UserManagerCreate_ShouldRefuseAnAccountOnAnotherAccountsRevertTarget()
    {
        (TestAccount owner, _, _) = await CompleteChangeAsync();

        IdentityResult result = await CreateWithUserManagerAsync(owner.Email);

        result.Errors.ShouldHaveSingleItem().Code.ShouldBe(EmailChangeRevertReservationValidator.ErrorCode);
        (await CountAccountsOnAsync(owner.Email)).ShouldBe(0);
    }

    /// <summary>
    /// Legacy data: another row reserves the address this account already sits on. A failed login saves the
    /// account without changing its address, so the validator must not refuse it, or the counter that leads
    /// to a lockout would never grow (#905).
    /// </summary>
    [Fact]
    public async Task TokenEndpoint_ShouldCountAFailedLogin_WhenAnotherRowReservesTheAccountsOwnAddress()
    {
        (Guid userId, string email) = await RegisterAnAccountWhoseAddressAnotherRowReservesAsync();

        using HttpResponseMessage response = await RequestPasswordGrantAsync(email, "WrongPass1!");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await LoadUserByIdAsync(userId)).AccessFailedCount.ShouldBe(1);
    }

    [Fact]
    public async Task ChangePassword_ShouldSucceed_WhenAnotherRowReservesTheAccountsOwnAddress()
    {
        const string newPassword = "NewPass99!";
        (_, string email) = await RegisterAnAccountWhoseAddressAnotherRowReservesAsync();
        string accessToken = await GetAccessTokenAsync(email, Password);

        using HttpRequestMessage request = new(HttpMethod.Post, "auth/change-password");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = JsonContent.Create(new ChangePasswordRequest(Password, newPassword));
        using HttpResponseMessage response = await ApiClient.Http.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using HttpResponseMessage login = await RequestPasswordGrantAsync(email, newPassword);
        login.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// The undo checks only its token, which outlives the reservation (ADR-0048). So another account can hold
    /// a live undo to the same address while this link still works. Taking the address would break that
    /// undo, so the move is refused as a taken address, and the password stays (#905).
    /// </summary>
    [Fact]
    public async Task RevertPage_Post_ShouldKeepThePassword_WhenAnotherAccountHoldsALiveUndoToTheSameAddress()
    {
        (TestAccount user, string newEmail, Guid userId) = await CompleteChangeAsync();
        string revertToken = EmailChangeEmailSpy.LastRevertTokenSentTo(user.Email)!;

        // This account's own hold has run out, while its link still works: the token keeps its own age.
        await BackdateArmingAsync(userId, TimeSpan.FromDays(15));
        (TestAccount other, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);
        await AccountStateFactory.ReserveAddressAsync(Factory.Services, other.Email, user.Email);

        HttpResponseMessage response = await PostToPageAsync(
            "/Account/RevertEmailChange",
            RevertUrl(userId, user.Email, newEmail, revertToken),
            RevertForm(userId, user.Email, newEmail, revertToken));

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("Poprzedni adres należy już do innego konta");

        ApplicationUser untouched = await LoadUserByIdAsync(userId);
        untouched.Email.ShouldBe(newEmail);
        untouched.PasswordHash.ShouldNotBeNull();
        (await CountAccountsOnAsync(user.Email)).ShouldBe(0);
    }

    /// <summary>
    /// The spy is reset first, for a chain that moves to the same address twice (A to B to A to B):
    /// otherwise the waits would return on the first move's mails.
    /// </summary>
    private async Task ChangeAndConfirmAsync(Guid userId, string currentEmail, string targetEmail)
    {
        string accessToken = await GetAccessTokenAsync(currentEmail, Password);
        EmailChangeEmailSpy.Reset();

        (await RequestChangeAsync(accessToken, targetEmail)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await EmailChangeEmailSpy.WaitForVerificationCaptureAsync(targetEmail);

        await ConfirmAsync(userId, targetEmail, EmailChangeEmailSpy.LastVerificationTokenSentTo(targetEmail)!);

        (await LoadUserByIdAsync(userId)).Email.ShouldBe(targetEmail);
        await EmailChangeEmailSpy.WaitForChangedNoticeCaptureAsync(targetEmail);
    }

    /// <summary>
    /// The state no current path creates: another account's row reserves the address this one sits on, as
    /// rows armed before the reservation existed could.
    /// </summary>
    private async Task<(Guid UserId, string Email)> RegisterAnAccountWhoseAddressAnotherRowReservesAsync()
    {
        (TestAccount user, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);
        (TestAccount holder, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);
        await AccountStateFactory.ReserveAddressAsync(Factory.Services, holder.Email, user.Email);

        return (await UserIdOfAsync(user.Email), user.Email);
    }

    /// <summary>A save straight through <c>UserManager</c>, with no reservation check of its own.</summary>
    private async Task<IdentityResult> MoveWithUserManagerAsync(Guid userId, string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString()))!;
        user.Email = email;

        return await userManager.UpdateAsync(user);
    }

    private async Task<IdentityResult> CreateWithUserManagerAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        ApplicationUser user = new()
        {
            UserName = Faker.Random.AlphaNumeric(16),
            Email = email
        };

        return await userManager.CreateAsync(user, Password);
    }

    private static string MixCase(string email) =>
        string.Concat(email.Select((character, index) =>
            index % 2 == 0 ? char.ToUpperInvariant(character) : char.ToLowerInvariant(character)));

    private async Task<(TestAccount User, string NewEmail, Guid UserId)> CompleteChangeAsync()
    {
        (TestAccount user, _) = await UserFactory.RegisterRandomUserWithRequestAsync(
            ApiClient, Faker, Password);

        string accessToken = await GetAccessTokenAsync(user.Email, Password);
        string newEmail = UserFactory.GenerateUniqueEmail(Faker);

        (await RequestChangeAsync(accessToken, newEmail)).StatusCode.ShouldBe(HttpStatusCode.OK);
        await EmailChangeEmailSpy.WaitForVerificationCaptureAsync(newEmail);

        Guid userId = await UserIdOfAsync(user.Email);
        await ConfirmAsync(userId, newEmail, EmailChangeEmailSpy.LastVerificationTokenSentTo(newEmail)!);

        // The confirm page answers 200 when it refuses too. Every test here relies on the account having
        // left its first address, so the reservation it checks really exists (#950).
        (await LoadUserByIdAsync(userId)).Email.ShouldBe(newEmail);
        await EmailChangeEmailSpy.WaitForRevertOfferAndNoticeCaptureAsync(user.Email, newEmail);

        return (user, newEmail, userId);
    }

    private async Task ConfirmAsync(Guid userId, string newEmail, string token)
    {
        HttpResponseMessage response = await PostToPageAsync(
            "/Account/ConfirmEmailChange",
            ConfirmUrl(userId, newEmail, token),
            new Dictionary<string, string>
            {
                ["UserId"] = userId.ToString(),
                ["Email"] = newEmail,
                ["Token"] = token
            });

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    /// <summary>
    /// Sends the form and waits for its delivery, then opens the page with a good link for the same address,
    /// as if the link had been mailed before the address was reserved.
    /// </summary>
    private async Task<RegistrationDoors> TryToRegisterOnAsync(string email)
    {
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
            new Uri("auth/register", UriKind.Relative),
            new RegisterRequest(email, AcceptedPrivacyPolicy: true, AcceptedTermsOfService: true));
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);

        OutboxMessage sent = (await OutboxAssertions.WaitForOutboxRowAsync(
            Factory, row => row.Type == nameof(RegistrationRequested) && row.IsProcessed())).ShouldNotBeNull();
        (await OutboxAssertions.WaitForInboxRowsAsync(Factory, sent.Id)).ShouldBe(1);

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        string token = scope.ServiceProvider.GetRequiredService<RegistrationLinkTokens>()
            .Create(email, DateTimeOffset.UtcNow);
        Result finished = await scope.ServiceProvider
            .GetRequiredService<ICommandHandler<CompleteRegistration.Command, Result>>()
            .Handle(
                new CompleteRegistration.Command(token, Faker.Random.AlphaNumeric(16), Password),
                CancellationToken.None);

        return new RegistrationDoors(
            LinkMailed: AccountConfirmationEmailSpy.RegistrationLinkEmailsTo(email).Count > 0,
            AccountCreated: finished.IsSuccess);
    }

    private async Task<HttpResponseMessage> RequestChangeAsync(string accessToken, string newEmail)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, "auth/account/change-email");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Content = JsonContent.Create(new ChangeEmailRequest(newEmail, Password));

        return await ApiClient.Http.SendAsync(request);
    }

    /// <summary>
    /// Mints a confirm token for an account the request leg would refuse, to reach the confirm leg's own
    /// guard: a token minted before the arming stays valid after it.
    /// </summary>
    private async Task<string> IssueConfirmTokenAsync(Guid userId, string newEmail)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        UserManager<ApplicationUser> userManager =
            scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        ApplicationUser user = (await userManager.FindByIdAsync(userId.ToString()))!;

        return await userManager.GenerateUserTokenAsync(
            user,
            EmailChangeTokenProvider.ProviderName,
            EmailChangeTokenProvider.PurposeFor(newEmail));
    }

    private async Task BackdateArmingAsync(Guid userId, TimeSpan age)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        ApplicationUser user = await db.Users.SingleAsync(row => row.Id == userId);
        user.EmailChangeRevertArmedAt = DateTimeOffset.UtcNow - age;
        await db.SaveChangesAsync();
    }

    private async Task ClearArmingTimestampAsync(Guid userId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        ApplicationUser user = await db.Users.SingleAsync(row => row.Id == userId);
        user.EmailChangeRevertArmedAt = null;
        await db.SaveChangesAsync();
    }

    private async Task<Guid> UserIdOfAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        return await db.Users
            .AsNoTracking()
            .Where(user => user.NormalizedEmail == email.ToUpperInvariant())
            .Select(user => user.Id)
            .SingleAsync();
    }

    private async Task<ApplicationUser> LoadUserByIdAsync(Guid userId)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        return await db.Users.AsNoTracking().SingleAsync(user => user.Id == userId);
    }

    /// <summary>
    /// A delivery is recorded only after all of its mails, so a test that checks for a missing mail can
    /// check right after this.
    /// </summary>
    private async Task<int> WaitForChangeRequestsDeliveredAsync(string newEmail)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        List<OutboxMessage> rows = await db.OutboxMessages.AsNoTracking()
            .Where(row => row.Type == nameof(EmailChangeRequested))
            .ToListAsync();

        int delivered = 0;
        foreach (OutboxMessage row in rows.Where(
                     row => JsonSerializer.Deserialize<EmailChangeRequested>(row.Payload)!.NewEmail == newEmail))
        {
            delivered += await OutboxAssertions.WaitForInboxRowsAsync(Factory, row.Id);
        }

        return delivered;
    }

    private async Task<int> CountAccountsOnAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        return await db.Users.AsNoTracking().CountAsync(user => user.NormalizedEmail == email.ToUpperInvariant());
    }

    private static Dictionary<string, string> RevertForm(Guid userId, string from, string to, string token) =>
        new()
        {
            ["UserId"] = userId.ToString(),
            ["From"] = from,
            ["To"] = to,
            ["Token"] = token
        };

    private static string ConfirmUrl(Guid userId, string newEmail, string token) =>
        $"/Account/ConfirmEmailChange?userId={userId}&email={Uri.EscapeDataString(newEmail)}"
        + $"&token={Uri.EscapeDataString(token)}";

    private static string RevertUrl(Guid userId, string from, string to, string token) =>
        $"/Account/RevertEmailChange?userId={userId}&from={Uri.EscapeDataString(from)}"
        + $"&to={Uri.EscapeDataString(to)}&token={Uri.EscapeDataString(token)}";

    private async Task<HttpResponseMessage> PostToPageAsync(
        string pagePath, string getUrl, Dictionary<string, string> formFields)
    {
        HttpResponseMessage pageResponse = await ApiClient.Http.GetAsync(new Uri(getUrl, UriKind.Relative));
        pageResponse.StatusCode.ShouldBe(HttpStatusCode.OK);

        string html = await pageResponse.Content.ReadAsStringAsync();
        Match match = AntiForgeryTokenRegex().Match(html);
        if (match.Success)
        {
            formFields["__RequestVerificationToken"] = match.Groups[1].Value;
        }

        using FormUrlEncodedContent content = new(formFields);
        using HttpRequestMessage request = new(HttpMethod.Post, pagePath) { Content = content };

        if (pageResponse.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? cookies))
        {
            foreach (string cookie in cookies)
            {
                request.Headers.Add("Cookie", cookie.Split(';')[0]);
            }
        }

        return await ApiClient.Http.SendAsync(request);
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();

    private sealed record RegistrationDoors(bool LinkMailed, bool AccountCreated)
    {
        public static RegistrationDoors BothOpen { get; } = new(true, true);

        public static RegistrationDoors BothClosed { get; } = new(false, false);
    }
}
