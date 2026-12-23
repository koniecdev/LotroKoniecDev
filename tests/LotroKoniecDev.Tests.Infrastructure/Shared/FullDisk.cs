using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using LotroKoniecDev.Infrastructure.Windows.DatFile;

namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>
/// While it lives, no file that <c>datexport.dll</c> writes can grow, as on a full disk with room only for the
/// journal. It replaces the library's own link to <c>SetEndOfFile</c>, so no other code in the process notices.
/// </summary>
internal sealed unsafe partial class FullDisk : IDisposable
{
    private const string DllName = "datexport.dll";

    private const string FunctionName = "SetEndOfFile";

    private const int DiskFullError = 112;

    private const uint PageReadWrite = 0x04;

    private static nint _setEndOfFile;
    private static int _changesLeft;
    private static Action? _beforeChange;

    private readonly nint* _link;
    private readonly nint _original;

    public void Dispose() => Write(_original);

    /// <param name="changesBeforeFull">How many changes of a file's length still work before the disk is full.</param>
    /// <param name="beforeChange">Runs before each change that still works. The library calls it, so it must not throw.</param>
    public FullDisk(int changesBeforeFull = 0, Action? beforeChange = null)
    {
        _link = FindLink((byte*)NativeLibrary.Load(DllName, typeof(DatFileHandler).Assembly, DllImportSearchPath.AssemblyDirectory));
        _original = *_link;
        _setEndOfFile = _original;
        _changesLeft = changesBeforeFull;
        _beforeChange = beforeChange;
        Write((nint)(delegate* unmanaged[Stdcall]<nint, int>)&RefuseToGrow);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static int RefuseToGrow(nint file)
    {
        if (_changesLeft > 0)
        {
            _changesLeft--;
            _beforeChange?.Invoke();
            return ((delegate* unmanaged[Stdcall]<nint, int>)_setEndOfFile)(file);
        }

        Marshal.SetLastSystemError(DiskFullError);
        return 0;
    }

    /// <summary>Walks the import table of the loaded library (PE format, 32-bit) to the entry of the function.</summary>
    private static nint* FindLink(byte* library)
    {
        const int importTableOffset = 24 + 96 + 8;
        const int descriptorSize = 20;
        byte* header = library + *(int*)(library + 0x3C);

        for (byte* descriptor = library + *(int*)(header + importTableOffset); *(int*)(descriptor + 12) != 0; descriptor += descriptorSize)
        {
            int* names = (int*)(library + *(int*)descriptor);
            nint* links = (nint*)(library + *(int*)(descriptor + 16));

            for (int i = 0; names[i] != 0; i++)
            {
                // A negative entry is imported by number and has no name. Two bytes stand before each name.
                if (names[i] > 0 && Marshal.PtrToStringAnsi((nint)(library + names[i] + 2)) == FunctionName)
                {
                    return links + i;
                }
            }
        }

        throw new InvalidOperationException($"{DllName} does not import {FunctionName}.");
    }

    private void Write(nint target)
    {
        if (!VirtualProtect(_link, (nuint)sizeof(nint), PageReadWrite, out uint protection))
        {
            throw new InvalidOperationException($"Windows did not let the test change the link to {FunctionName}.");
        }

        *_link = target;
        _ = VirtualProtect(_link, (nuint)sizeof(nint), protection, out _);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualProtect(void* address, nuint size, uint protection, out uint oldProtection);
}
