using System.Runtime.InteropServices;

namespace LotroKoniecDev.DesktopApp;

/// <summary>Windows' own message box, for a start that ends before Avalonia runs.</summary>
internal static partial class NativeMessageBox
{
    private const uint IconInformation = 0x00000040;
    private const uint SetForeground = 0x00010000;

    public static void Show(string text, string caption) =>
        MessageBoxW(IntPtr.Zero, text, caption, IconInformation | SetForeground);

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
