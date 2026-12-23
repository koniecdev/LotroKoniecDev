namespace LotroKoniecDev.Infrastructure.Tests.Integration.Shared;

/// <summary>
/// A server that takes the request and never answers. The wait has a maximum length, so a cancel that never
/// arrives fails the test instead of hanging the run.
/// </summary>
internal sealed class SilentHttpMessageHandler : HttpMessageHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        throw new InvalidOperationException("The request was never cancelled.");
    }
}
