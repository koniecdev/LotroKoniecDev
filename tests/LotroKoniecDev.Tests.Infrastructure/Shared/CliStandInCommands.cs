using Spectre.Console;
using Spectre.Console.Cli;

namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>The exception a stand-in command throws, registered in the container by the test.</summary>
internal sealed record CommandFault(Exception Exception);

/// <summary>Never registered, so a command that needs it fails the container's check at build.</summary>
internal interface IUnregisteredDependency;

internal sealed class ThrowingCommand : Command
{
    private readonly CommandFault _fault;

    public override int Execute(CommandContext context, CancellationToken cancellationToken) => throw _fault.Exception;

    public ThrowingCommand(CommandFault fault)
    {
        _fault = fault;
    }
}

internal sealed class ThrowingConstructorCommand : Command
{
    public override int Execute(CommandContext context, CancellationToken cancellationToken) => 0;

    public ThrowingConstructorCommand(CommandFault fault)
    {
        throw fault.Exception;
    }
}

internal sealed class UnregisteredDependencyCommand : Command
{
    public override int Execute(CommandContext context, CancellationToken cancellationToken) => 0;

    public UnregisteredDependencyCommand(IUnregisteredDependency dependency)
    {
        ArgumentNullException.ThrowIfNull(dependency);
    }
}

/// <summary>A required argument, a number option and a check, for the command lines Spectre refuses.</summary>
internal sealed class NamedCommand : Command<NamedCommand.Settings>
{
    public const string RefusedName = "Gollum";

    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken) => 0;

    internal sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<NAME>")]
        public string Name { get; init; } = string.Empty;

        [CommandOption("--count")]
        public int Count { get; init; }

        public override ValidationResult Validate() =>
            Name == RefusedName ? ValidationResult.Error("This name is refused.") : ValidationResult.Success();
    }
}

/// <summary>Two options with one name: a configuration error of ours, not the user's.</summary>
internal sealed class DuplicateOptionCommand : Command<DuplicateOptionCommand.Settings>
{
    public override int Execute(CommandContext context, Settings settings, CancellationToken cancellationToken) => 0;

    internal sealed class Settings : CommandSettings
    {
        [CommandOption("--twice")]
        public string? First { get; init; }

        [CommandOption("--twice")]
        public string? Second { get; init; }
    }
}
