namespace LotroKoniecDev.Cli;

internal interface IOperationStatusReporter
{
    void Report(string message);

    /// <summary>An exception a command caught but did not expect: it goes to patcher.log too, with its stack trace.</summary>
    void ReportUnexpected(Exception exception);
}
