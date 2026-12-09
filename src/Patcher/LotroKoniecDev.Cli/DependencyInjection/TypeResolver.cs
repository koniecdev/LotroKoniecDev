using Microsoft.Extensions.DependencyInjection;
using Spectre.Console.Cli;

namespace LotroKoniecDev.Cli.DependencyInjection;

public sealed class TypeResolver : ITypeResolver, IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;

    public TypeResolver(ServiceProvider provider)
    {
        _provider = provider;
        // One scope for the whole process, which runs one command. Resolving from the root provider
        // would throw under ValidateScopes, because the commands depend on scoped handlers.
        _scope = provider.CreateScope();
    }

    public object? Resolve(Type? type)
    {
        if (type is null)
        {
            return null;
        }

        try
        {
            return _scope.ServiceProvider.GetService(type);
        }
        catch (Exception ex) when (ex is not CommandAppException)
        {
            // The mark tells the CLI's exception handler that a build crashed (#1672).
            throw new ServiceResolutionException(type, ex);
        }
    }

    public void Dispose()
    {
        _scope.Dispose();
        _provider.Dispose();
    }
}
