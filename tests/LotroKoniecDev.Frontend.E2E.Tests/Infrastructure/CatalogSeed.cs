using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

/// <summary>
/// The quests of the catalog flow, seeded once per stack. The website has no page for this upload yet (#1952), so
/// the zip goes straight to the API with the admin's token. An import replaces every quest, so a flow that
/// imports another zip must carry these quests too.
/// </summary>
internal sealed class CatalogSeed
{
    /// <summary>Two pages of 25.</summary>
    internal const int Quests = 26;

    /// <summary>The one quest that also names a text we have no row for.</summary>
    internal const int QuestWithAMissingText = 1;

    /// <summary>Each quest has a text file of its own, from this number up.</summary>
    internal const int FirstFileId = 620_757_100;

    /// <summary>The GossipId of a quest's name in the real files.</summary>
    internal const int NameGossipId = 228_870_261;

    private const int DescriptionGossipId = 54_354_734;
    private const int FirstDid = 1_879_900_000;
    private const string TestClientId = "lotrokoniecdev-test";

    private bool _seeded;

    /// <summary>In every quest's name, so the flow finds its own quests.</summary>
    public string Token { get; } = $"catlg{Guid.NewGuid():N}"[..13];

    public string NameOf(int quest) => string.Create(CultureInfo.InvariantCulture, $"Quest {quest:00} of {Token}");

    /// <summary>The rows of the quests' names must be in the database first (<see cref="TranslationRowsSeed"/>).</summary>
    public async Task EnsureSeededAsync(string authApiBaseUrl, string tmsApiBaseUrl, TestUser admin)
    {
        if (_seeded)
        {
            return;
        }

        using HttpClient client = new();
        string accessToken = await GetAccessTokenAsync(client, authApiBaseUrl, admin);
        await ImportAsync(client, tmsApiBaseUrl, accessToken);
        _seeded = true;
    }

    private static async Task<string> GetAccessTokenAsync(HttpClient client, string authApiBaseUrl, TestUser admin)
    {
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["grant_type"] = "password",
            ["username"] = admin.Email,
            ["password"] = admin.Password,
            ["client_id"] = TestClientId,
            ["scope"] = "email profile roles api"
        });
        using HttpResponseMessage response = await client.PostAsync(new Uri($"{authApiBaseUrl}/connect/token"), form);
        await ThrowUnlessOkAsync(response);
        JsonElement token = await response.Content.ReadFromJsonAsync<JsonElement>();

        return token.GetProperty("access_token").GetString()
            ?? throw new InvalidOperationException("The token answer has no access token.");
    }

    private async Task ImportAsync(HttpClient client, string tmsApiBaseUrl, string accessToken)
    {
        byte[] zip = CompanionZip.Of(
            (CompanionZip.Quests, QuestsXml()),
            (CompanionZip.QuestCategories, """<enum name="QuestCategory"><entry code="22" name="key:620757000:257582277"/></enum>"""),
            (CompanionZip.QuestCategoryLabels, """<labels locale="en"><label key="key:620757000:257582277" value="Shire"/></labels>"""));
        using MultipartFormDataContent form = new()
        {
            { new ByteArrayContent(zip), "file", "companion.zip" },
            { new StringContent("Browser tests"), "datasetLabel" }
        };
        using HttpRequestMessage request = new(HttpMethod.Post, $"{tmsApiBaseUrl}/api/v1/catalog-entries/import") { Content = form };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using HttpResponseMessage response = await client.SendAsync(request);
        await ThrowUnlessOkAsync(response);
    }

    private string QuestsXml()
    {
        StringBuilder xml = new("<quests>");
        for (int quest = 1; quest <= Quests; quest++)
        {
            int fileId = FirstFileId + quest;
            string description = quest == QuestWithAMissingText ? $"description=\"key:{fileId}:{DescriptionGossipId}\"" : string.Empty;
            xml.AppendLine(
                CultureInfo.InvariantCulture,
                $"""<quest id="{FirstDid + quest}" name="{NameOf(quest)}" rawName="key:{fileId}:{NameGossipId}" category="22" level="{quest}" {description}/>""");
        }

        return xml.Append("</quests>").ToString();
    }

    private static async Task ThrowUnlessOkAsync(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"{response.RequestMessage?.RequestUri} answered {(int)response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        }
    }
}
