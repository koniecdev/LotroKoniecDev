using System.Diagnostics;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// The API as its own process, as a container starts it, from this suite's output folder. Only a real process
/// shows the exit code and what a refused start leaves out (#1822).
/// </summary>
internal static class ApiProcess
{
    private static readonly TimeSpan Timeout = TimeSpan.FromMinutes(2);

    public static async Task<ApiProcessResult> RunAsync(string connectionString, params string[] arguments)
    {
        ProcessStartInfo startInfo = new("dotnet")
        {
            // The content root, so the appsettings files are found.
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            Environment =
            {
                ["ASPNETCORE_ENVIRONMENT"] = "Production",
                ["DOTNET_ENVIRONMENT"] = "Production",
                ["ConnectionStrings__TranslationDatabase"] = connectionString
            }
        };

        startInfo.ArgumentList.Add(Path.Combine(AppContext.BaseDirectory, $"{typeof(Program).Assembly.GetName().Name}.dll"));
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("The API process did not start.");

        // Read both pipes at once: reading one to its end first can block when the other fills up.
        Task<string> outputTask = process.StandardOutput.ReadToEndAsync();
        Task<string> errorTask = process.StandardError.ReadToEndAsync();

        using CancellationTokenSource timeout = new(Timeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException($"The API process did not end within {Timeout}. Output: {await outputTask}");
        }

        return new ApiProcessResult(process.ExitCode, await outputTask, await errorTask);
    }
}
