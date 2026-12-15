using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.GameLaunching;

/// <summary>
/// Starts only the launcher, with no download and no patch: with the translation off, and after a clean start
/// set the game file aside (spec 0022). Every other start goes through <see cref="GameLaunchingCommand"/>.
/// </summary>
public sealed record StartLauncherCommand(string GameFolder) : ICommand<Result>;
