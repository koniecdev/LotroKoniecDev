namespace LotroKoniecDev.Application.Abstractions;

/// <summary>
/// Points the texts whose font has no Polish letters to a font that has them (ADR-0083). It changes only the
/// numbers that name a font, never a text, so the source guard of ADR-0047 has nothing to check here.
/// </summary>
public interface IGameFontService
{
    /// <returns>
    /// <c>true</c> when the game file is damaged: it lost a record that the game cannot do without, and only
    /// „Napraw teksty” brings it back. A step that failed in any other way is only logged, and the next run tries
    /// again.
    /// </returns>
    /// <remarks>
    /// It never throws, unlike <see cref="ISubFileWipeDetector"/>: it runs after the texts are written, so an
    /// exception would stop a launch that has nothing left to wait for.
    /// </remarks>
    bool ReplaceFonts(string datFilePath);
}
