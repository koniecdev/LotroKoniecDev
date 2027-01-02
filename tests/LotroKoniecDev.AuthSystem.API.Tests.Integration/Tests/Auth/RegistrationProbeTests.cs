using System.Text.RegularExpressions;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// The two probes of #1151: each asks a second question whose answer used to show whether the address of a
/// first registration was free. Both send the body of the old form, with a username and a password the
/// prober knows.
/// </summary>
public sealed partial class RegistrationProbeTests : EndpointsTestBase
{
    private const string ProbePassword = "ProbePass1!";

    private static readonly Uri RegisterEndpoint = new("auth/register", UriKind.Relative);
    private static readonly Uri LoginPage = new("/Account/Login", UriKind.Relative);

    [Fact]
    public async Task RegisterThenSignIn_ShouldAnswerTheSame_ForAFreeAndATakenAddress()
    {
        // Arrange
        string freeEmail = UserFactory.GenerateUniqueEmail(Faker);
        (TestAccount taken, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        await RegisterAsync(NewUsername(), freeEmail);
        await RegisterAsync(NewUsername(), taken.Email);

        // Act
        string freeAnswer = await SignInAlertAsync(freeEmail);
        string takenAnswer = await SignInAlertAsync(taken.Email);

        // Assert
        freeAnswer.ShouldContain("Nieprawidłowy e-mail lub hasło.");
        freeAnswer.ShouldBe(takenAnswer);
    }

    [Fact]
    public async Task RegisterTwiceWithOneNewUsername_ShouldAnswerTheSame_ForAFreeAndATakenAddress()
    {
        // Arrange
        string freeEmail = UserFactory.GenerateUniqueEmail(Faker);
        (TestAccount taken, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        string usernameSentWithTheFreeOne = NewUsername();
        string usernameSentWithTheTakenOne = NewUsername();
        await RegisterAsync(usernameSentWithTheFreeOne, freeEmail);
        await RegisterAsync(usernameSentWithTheTakenOne, taken.Email);

        // Act
        (HttpStatusCode Status, string Body) afterTheFreeOne =
            await RegisterAsync(usernameSentWithTheFreeOne, UserFactory.GenerateUniqueEmail(Faker));
        (HttpStatusCode Status, string Body) afterTheTakenOne =
            await RegisterAsync(usernameSentWithTheTakenOne, UserFactory.GenerateUniqueEmail(Faker));

        // Assert
        afterTheFreeOne.Status.ShouldBe(HttpStatusCode.Accepted);
        afterTheFreeOne.ShouldBe(afterTheTakenOne);
    }

    public RegistrationProbeTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    private string NewUsername() => Faker.Random.AlphaNumeric(16);

    private async Task<(HttpStatusCode Status, string Body)> RegisterAsync(string username, string email)
    {
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, new
        {
            username,
            email,
            password = ProbePassword,
            acceptedPrivacyPolicy = true,
            acceptedTermsOfService = true
        });

        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    /// <summary>
    /// The whole alert, so a resend link counts as a difference too.
    /// </summary>
    private async Task<string> SignInAlertAsync(string email)
    {
        using HttpClient browser = Factory.CreateClient();
        string form = await browser.GetStringAsync(LoginPage);
        using FormUrlEncodedContent content = new(new Dictionary<string, string>
        {
            ["Email"] = email,
            ["Password"] = ProbePassword,
            ["__RequestVerificationToken"] = AntiForgeryTokenRegex().Match(form).Groups[1].Value
        });

        using HttpResponseMessage response = await browser.PostAsync(LoginPage, content);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        Match alert = AlertRegex().Match(await response.Content.ReadAsStringAsync());
        alert.Success.ShouldBeTrue("A refused sign-in must show an alert.");
        return alert.Value;
    }

    [GeneratedRegex("""name="__RequestVerificationToken".*?value="([^"]+)""")]
    private static partial Regex AntiForgeryTokenRegex();

    [GeneratedRegex("""<div class="auth-alert" role="alert".*?</div>\s*</div>""", RegexOptions.Singleline)]
    private static partial Regex AlertRegex();
}
