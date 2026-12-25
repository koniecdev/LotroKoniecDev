namespace LotroKoniecDev.Domain.Models;

/// <summary>
/// What <see cref="GameFontRule"/> found in one record of the game file.
/// </summary>
/// <param name="NewData">The whole record with the new font numbers, or <c>null</c> when nothing in it is replaced.</param>
/// <param name="LeftAloneCount">
/// How many numbers of a font without Polish letters stay in the record: the file does not list the new font, or
/// the default font record holds more than one such number.
/// </param>
public sealed record GameFontChange(byte[]? NewData, int LeftAloneCount);
