using System.Runtime.InteropServices;

namespace LotroKoniecDev.DesktopApp;

/// <summary>Windows' own message box, for a start that ends before Avalonia runs.</summary>
internal static partial class NativeMessageBox
{
    private const uint IconInformation = 0x00000040;
    private const uint IconWarning = 0x00000030;
    private const uint IconQuestion = 0x00000020;
    private const uint YesNo = 0x00000004;
    private const uint SecondButtonIsDefault = 0x00000100;
    private const uint SetForeground = 0x00010000;
    private const int AnswerYes = 6;

    public static void Show(string text, string caption) =>
        MessageBoxW(IntPtr.Zero, text, caption, IconInformation | SetForeground);

    public static void ShowWarning(string text, string caption) =>
        MessageBoxW(IntPtr.Zero, text, caption, IconWarning | SetForeground);

    /// <summary>"No" is the default button, so Enter never says yes by accident (spec 0022).</summary>
    public static bool AskYesNo(string text, string caption) =>
        MessageBoxW(IntPtr.Zero, text, caption, YesNo | IconQuestion | SecondButtonIsDefault | SetForeground) == AnswerYes;

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int MessageBoxW(IntPtr owner, string text, string caption, uint type);
}
