namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

#pragma warning disable CA1515
public sealed class TestApiClient
#pragma warning restore CA1515
{
    public HttpClient Http { get; }
    public JsonSerializerOptions JsonOptions { get; }

    /// <summary>
    /// The services of the host that answers <see cref="Http"/>, for a state no endpoint can make.
    /// </summary>
    public IServiceProvider Services { get; }

    public TestApiClient(HttpClient httpClient, JsonSerializerOptions jsonSerializerOptions, IServiceProvider services)
    {
        Http = httpClient;
        JsonOptions = jsonSerializerOptions;
        Services = services;
    }
}
