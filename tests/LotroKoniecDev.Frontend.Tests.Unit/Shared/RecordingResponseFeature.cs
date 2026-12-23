using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace LotroKoniecDev.Frontend.Tests.Unit.Shared;

/// <summary>
/// Lets a test start the response by hand. It runs the callbacks oldest first, the opposite of a real
/// server, so it proves nothing about their order.
/// </summary>
internal sealed class RecordingResponseFeature : IHttpResponseFeature
{
    private readonly List<(Func<object, Task> Callback, object State)> _onStarting = [];

    public int StatusCode { get; set; } = StatusCodes.Status200OK;
    public string? ReasonPhrase { get; set; }
    public IHeaderDictionary Headers { get; set; } = new HeaderDictionary();
    public Stream Body { get; set; } = Stream.Null;
    public bool HasStarted { get; private set; }

    public void OnStarting(Func<object, Task> callback, object state) => _onStarting.Add((callback, state));

    public void OnCompleted(Func<object, Task> callback, object state)
    {
    }

    public async Task FireOnStartingAsync()
    {
        HasStarted = true;
        foreach ((Func<object, Task> callback, object state) in _onStarting)
        {
            await callback(state);
        }
    }
}
