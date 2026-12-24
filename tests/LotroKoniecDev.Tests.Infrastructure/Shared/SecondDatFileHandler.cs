using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Infrastructure.Diagnostics;
using LotroKoniecDev.Infrastructure.Windows.DatFile;

namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>
/// A <see cref="DatFileHandler"/> from a second copy of its assembly, for a test where <c>datexport.dll</c> fails
/// to load. The first copy cannot show that: .NET binds a native function once, for the whole process.
/// </summary>
internal sealed class SecondDatFileHandler : IDisposable
{
    private const string DllName = "datexport.dll";

    private readonly object _handler;

    public IDatFileHandler Handler => (IDatFileHandler)_handler;

    public IDatVersionReader VersionReader => (IDatVersionReader)_handler;

    /// <summary>Thrown by the first call of each native function while it is set. A function that ran before still works.</summary>
    public Exception? LoadFailure { get; set; }

    public void Dispose()
    {
        LoadFailure = null;
        Handler.Dispose();
    }

    public SecondDatFileHandler()
    {
        Assembly first = typeof(DatFileHandler).Assembly;
        Assembly second = new AssemblyLoadContext(nameof(SecondDatFileHandler)).LoadFromAssemblyPath(first.Location);
        NativeLibrary.SetDllImportResolver(
            second,
            (name, _, searchPath) => LoadFailure is null || name != DllName ? NativeLibrary.Load(name, first, searchPath) : throw LoadFailure);

        _handler = Activator.CreateInstance(second.GetType(typeof(DatFileHandler).FullName!)!, new WriteAccessChecker())!;
    }
}
