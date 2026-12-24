using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>
/// A real DAT of 1 MB with no subfile of ours, made by <c>datexport.dll</c> itself, so a test can run the real
/// library with no game file.
/// </summary>
internal static partial class SmallDat
{
    private const string DllName = "datexport.dll";

    /// <summary><c>DatFileHandler</c> asks for the handles 0 and 1, and the library keeps one list for the whole process.</summary>
    private const int Handle = 2;

    // The values the game's own DAT has. The library refuses to create a file with another game-data version.
    private const int BlockSize = 256;
    private const int VnumDatFile = 112;
    private const int VnumGameData = 3;
    private const int VnumGameDataMajor = 3;
    private const byte VnumGameDataMinor = 3;

    public static void Create(string datFilePath)
    {
        string emptyGuid = Guid.Empty.ToString();
        int result = CreateDatFile(
            Handle, datFilePath, 0, BlockSize, VnumDatFile, VnumGameData, VnumGameDataMajor, VnumGameDataMinor, emptyGuid, emptyGuid);
        if (result != Handle)
        {
            throw new InvalidOperationException($"datexport.dll could not create {datFilePath}: {result}");
        }

        CloseDatFile(result);
    }

    [LibraryImport(DllName)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial void CloseDatFile(int datFileHandle);

    /// <summary>Only the tests call this function. The names are our reading of what an open of the new file gives back.</summary>
    [LibraryImport(DllName, StringMarshalling = StringMarshalling.Custom, StringMarshallingCustomType = typeof(AnsiStringMarshaller))]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    private static partial int CreateDatFile(
        int datFileHandle,
        string fileName,
        int unknown,
        int blockSize,
        int vnumDatFile,
        int vnumGameData,
        int vnumGameDataMajor,
        byte vnumGameDataMinor,
        string datIdStamp,
        string firstIterGuid);
}
