namespace LotroKoniecDev.Cli.DependencyInjection;

/// <summary>
/// Marks a crash while the container built a command or a type Spectre asked for (#1672). Spectre wraps it
/// in the same exception type as a value the user typed that does not convert, so without the mark the
/// crash would read as a wrong argument.
/// </summary>
internal sealed class ServiceResolutionException : Exception
{
    public ServiceResolutionException(Type type, Exception innerException)
        : base($"Building '{type}' failed.", innerException)
    {
    }
}
