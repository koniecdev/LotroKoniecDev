using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using DotNet.Testcontainers.Containers;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.Tests.Shared;
using Testcontainers.RabbitMq;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Messaging;

/// <summary>
/// Proves on the servers' broker image that the command <c>scripts/hetzner/deploy.sh</c> runs turns on
/// every stable feature flag (#1742). The deploy only warns when it fails, so this test is what turns a
/// Dependabot pull request red when a new broker changes the command. The arguments are read from the
/// script. <c>scripts/ci/classify-changes.sh</c> lists the script as code, so a script-only change still
/// runs this test.
/// </summary>
public sealed partial class StableFeatureFlagsTests : IAsyncLifetime
{
    /// <summary>
    /// A new broker turns on every stable flag by itself. An empty list leaves them off, as an update does.
    /// </summary>
    private readonly RabbitMqContainer _broker = new RabbitMqBuilder(RabbitMqImage.Name)
        .WithEnvironment("RABBITMQ_FEATURE_FLAGS", "")
        .Build();

    public async Task InitializeAsync()
    {
        await _broker.StartAsync();
    }

    public async Task DisposeAsync()
    {
        await _broker.DisposeAsync();
    }

    [Fact]
    public async Task Broker_AfterTheDeployedCommand_ShouldHaveEveryStableFeatureFlagOn()
    {
        // Arrange
        string deployScript = await File.ReadAllTextAsync(
            Path.Combine(FindSolutionDirectory(), "scripts", "hetzner", "deploy.sh"));
        string[] deployedArguments = ReadDeployedArguments(deployScript);
        string[] offBefore = await ListStableFlagsThatAreOffAsync();
        offBefore.ShouldNotBeEmpty("every stable flag was on before the command, so this test would prove nothing");

        // Act
        await RunRabbitMqCtlAsync(deployedArguments);

        // Assert
        string[] offAfter = await ListStableFlagsThatAreOffAsync();
        offAfter.ShouldBeEmpty();
    }

    private async Task<string[]> ListStableFlagsThatAreOffAsync()
    {
        string json = await RunRabbitMqCtlAsync(
            "list_feature_flags", "name", "state", "stability", "--formatter", "json");
        JsonObject[] flags = JsonNode.Parse(json)!.AsArray().Select(flag => flag!.AsObject()).ToArray();

        return flags
            .Where(flag => flag["stability"]!.GetValue<string>() == "stable")
            .Where(flag => flag["state"]!.GetValue<string>() != "enabled")
            .Select(flag => flag["name"]!.GetValue<string>())
            .ToArray();
    }

    /// <summary>
    /// It runs as root, which is safe here because the broker has fully started and written its Erlang
    /// cookie. The wait has a limit, because <c>enable_feature_flag</c> has none of its own.
    /// </summary>
    private async Task<string> RunRabbitMqCtlAsync(params string[] arguments)
    {
        using CancellationTokenSource timeout = new(RabbitMqBrokerFixture.WaitLimit);
        ExecResult result;
        try
        {
            result = await _broker.ExecAsync(["rabbitmqctl", .. arguments], timeout.Token);
        }
        catch (OperationCanceledException exception) when (timeout.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"rabbitmqctl {arguments[0]} did not finish within {RabbitMqBrokerFixture.WaitLimit.TotalSeconds:0} s.", exception);
        }

        return result.ExitCode == 0
            ? result.Stdout
            : throw new InvalidOperationException(
                $"rabbitmqctl {arguments[0]} failed (exit code {result.ExitCode}).\nStdout:\n{result.Stdout}\nStderr:\n{result.Stderr}");
    }

    /// <summary>
    /// Reads <c>enable_feature_flag</c> and the words after it from the one line of code that has them.
    /// </summary>
    private static string[] ReadDeployedArguments(string script)
    {
        MatchCollection matches = DeployedCommand().Matches(script);

        return matches.Count == 1
            ? matches[0].Groups["arguments"].Value.Split(' ')
            : throw new InvalidOperationException(
                $"deploy.sh must have exactly one line of code with 'enable_feature_flag <arguments>', but it has {matches.Count}.");
    }

    private static string FindSolutionDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "LotroKoniecDev.slnx")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find the solution directory (LotroKoniecDev.slnx) above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex(@"^[^#\r\n]*\b(?<arguments>enable_feature_flag( [A-Za-z0-9_-]+)+)", RegexOptions.Multiline)]
    private static partial Regex DeployedCommand();
}
