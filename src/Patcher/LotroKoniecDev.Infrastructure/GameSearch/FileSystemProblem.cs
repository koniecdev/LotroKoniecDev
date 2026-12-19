namespace LotroKoniecDev.Infrastructure.GameSearch;

/// <summary>
/// What Windows answered, kept whole for the log: many different Windows errors reach .NET as a plain
/// <see cref="IOException"/>, and only the HResult tells them apart (#1682).
/// </summary>
public sealed record FileSystemProblem(string ExceptionType, int HResult, string Message)
{
    public static FileSystemProblem From(Exception exception) =>
        new(exception.GetType().Name, exception.HResult, exception.Message);
}
