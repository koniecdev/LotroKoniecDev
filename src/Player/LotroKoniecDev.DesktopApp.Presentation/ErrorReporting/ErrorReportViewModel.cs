using System.ComponentModel;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Monads;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;

/// <summary>
/// One report next to one error (spec 0020). Only <see cref="SendAsync"/> sends, and only the player's click
/// calls it. Each place that shows errors has its own, so a new error there replaces only its own report.
/// </summary>
/// <remarks>
/// The preview, the copy and the send all use <see cref="CurrentPayload"/>, so the player sees the very text that
/// goes out.
/// </remarks>
public sealed partial class ErrorReportViewModel : INotifyPropertyChanged
{
    /// <summary>
    /// The website's own footer builds the same address. It is fixed here, because the app has no website
    /// address to resolve it from.
    /// </summary>
    internal const string PrivacyPolicyAddress = "https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app";

    private const string UnexpectedErrorCode = "ErrorReport.Unexpected";

    private readonly ICommandHandler<SendErrorReportCommand, Result> _sendHandler;
    private readonly ErrorReportBuilder _builder;
    private readonly IDesktopLogReader _logReader;
    private readonly InstalledAppVersion _installedVersion;
    private readonly IExplorer _explorer;
    private readonly ITextClipboard _clipboard;
    private readonly ILogger<ErrorReportViewModel> _logger;
    private ErrorReportDraft? _draft;
    private ErrorReportPayload? _payload;

    /// <summary>The report of a newer error, which waits until the answer about this one is on screen.</summary>
    private ErrorReportDraft? _next;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ErrorReportState State { get; private set; } = ErrorReportState.Hidden;

    public bool IsVisible => State != ErrorReportState.Hidden;

    /// <summary>The report is about a run that crashed, and the player has not answered yet.</summary>
    public bool IsCrashQuestionVisible => IsCrash && CanSend();

    /// <summary>
    /// After a crash the report window is the only place that shows the report's number, so it stays open while a
    /// send is on its way. The sender gives up by itself after half a minute.
    /// </summary>
    public bool IsWindowCloseAllowed => !IsCrash || !IsSending;

    public bool IsSending => State == ErrorReportState.Sending;

    /// <summary>The note, the comment and the buttons go once the report is sent: there is nothing left to choose.</summary>
    public bool IsChoiceVisible => IsVisible && !IsSent;

    public bool IsCommentEditable => CanSend();

    /// <summary>It lists what goes out, so it names the log only when the report holds one.</summary>
    public string NoteText => _draft is { LogText.Length: 0 } ? ErrorReportTexts.NoteWithoutLog : ErrorReportTexts.Note;

    public bool IsFailed => State == ErrorReportState.Failed;

    public string SendText => IsFailed ? ErrorReportTexts.SendAgain : ErrorReportTexts.Send;

    public string CloseText => IsCrashQuestionVisible ? ErrorReportTexts.Decline : ErrorReportTexts.Close;

    /// <summary>What became of the last send.</summary>
    public string? StatusText { get; private set; }

    public bool IsStatusVisible => StatusText is not null;

    /// <summary>
    /// What became of an earlier report, when a newer error took its place during the send. It has a line of its
    /// own: a copy or a link writes to the notice, and the number of the earlier report must outlive that.
    /// </summary>
    public string? EarlierStatusText { get; private set; }

    public bool IsEarlierStatusVisible => EarlierStatusText is not null;

    /// <summary>What became of the last copy, or the address Explorer could not open.</summary>
    public string? NoticeText { get; private set; }

    public bool IsNoticeVisible => NoticeText is not null;

    /// <summary>
    /// A change during a send, or after it, is refused: the window would show a comment that did not go out.
    /// </summary>
    public string Comment
    {
        get;
        set
        {
            if (IsCommentEditable)
            {
                field = CutToLimit(value ?? string.Empty);
                _payload = null;
            }

            OnPropertyChanged(nameof(Comment));
            OnPropertyChanged(nameof(EventText));
        }
    } = string.Empty;

    public string EventText => CurrentPayload()?.EventJson ?? string.Empty;

    public string LogText => CurrentPayload()?.LogText ?? string.Empty;

    public bool IsLogMissing => IsVisible && LogText.Length == 0;

    public DelegateCommand SendCommand { get; }

    public DelegateCommand CopyCommand { get; }

    public DelegateCommand OpenLogFolderCommand { get; }

    public DelegateCommand OpenPrivacyPolicyCommand { get; }

    private bool IsSent => State == ErrorReportState.Sent;

    private bool IsCrash => _draft is { IsCrash: true };

    public void Offer(ErrorReportFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);

        Show(new ErrorReportDraft(
            Guid.NewGuid(),
            failure,
            DateTimeOffset.UtcNow,
            IsCrash: false,
            ErrorReportVersions.Current(_installedVersion.Value),
            _logReader.ReadTail(_logReader.ReadLength())));
    }

    public void OfferCrash(CrashReport crash)
    {
        ArgumentNullException.ThrowIfNull(crash);

        Show(new ErrorReportDraft(
            Guid.NewGuid(), crash.Failure, crash.OccurredAt, IsCrash: true, crash.Versions, _logReader.ReadTail(crash.LogLength)));
    }

    /// <summary>Takes the report away, unless it is on its way: see <see cref="Show"/>.</summary>
    public void Clear() => Show(null);

    public async Task SendAsync()
    {
        if (!CanSend() || CurrentPayload() is not { } payload)
        {
            return;
        }

        Enter(ErrorReportState.Sending, ErrorReportTexts.Sending);
        Result sent = await RunSendAsync(payload);
        string outcome = sent.IsSuccess ? ErrorReportTexts.Sent(payload.ReportNumber) : ErrorReportTexts.NotSent(sent.Error);
        Enter(sent.IsSuccess ? ErrorReportState.Sent : ErrorReportState.Failed, outcome);

        if (_next is { } next)
        {
            _next = null;
            Show(next, sent.IsSuccess ? outcome : ErrorReportTexts.EarlierNotSent);
        }
    }

    public async Task CopyAsync()
    {
        if (CurrentPayload() is not { } payload)
        {
            return;
        }

        try
        {
            bool copied = await _clipboard.SetTextAsync($"{payload.EventJson}\n\n{payload.LogText}");
            ShowNotice(copied ? ErrorReportTexts.Copied : ErrorReportTexts.CopyFailed);
        }
        catch (Exception ex)
        {
            // Another program can hold the clipboard, and Windows then refuses the write.
            LogCopyFailed(_logger, ex);
            ShowNotice(ErrorReportTexts.CopyFailed);
        }
    }

    public ErrorReportViewModel(
        ICommandHandler<SendErrorReportCommand, Result> sendHandler,
        ErrorReportBuilder builder,
        IDesktopLogReader logReader,
        InstalledAppVersion installedVersion,
        IExplorer explorer,
        ITextClipboard clipboard,
        ILogger<ErrorReportViewModel> logger)
    {
        _sendHandler = sendHandler;
        _builder = builder;
        _logReader = logReader;
        _installedVersion = installedVersion;
        _explorer = explorer;
        _clipboard = clipboard;
        _logger = logger;

        SendCommand = new DelegateCommand(() => SendAsync().Forget(_logger), CanSend);
        CopyCommand = new DelegateCommand(() => CopyAsync().Forget(_logger), () => _draft is not null);
        OpenLogFolderCommand = new DelegateCommand(() => Open(_logReader.LogFolder), () => true);
        OpenPrivacyPolicyCommand = new DelegateCommand(() => Open(PrivacyPolicyAddress), () => true);
    }

    /// <summary>Built at the first need, and again after the comment changed.</summary>
    private ErrorReportPayload? CurrentPayload() =>
        _draft is null ? null : _payload ??= _builder.Build(_draft, Comment).Value;

    private bool CanSend() => State is ErrorReportState.Ready or ErrorReportState.Failed;

    /// <summary>A handler answers with a <see cref="Result"/>, so an exception here is a bug. The app keeps running.</summary>
    private async Task<Result> RunSendAsync(ErrorReportPayload payload)
    {
        try
        {
            return await Task.Run(async () => await _sendHandler.Handle(new SendErrorReportCommand(payload), CancellationToken.None));
        }
        catch (Exception ex)
        {
            LogUnexpectedFailure(_logger, ex);
            return Result.Failure(Error.Failure(UnexpectedErrorCode, ex.Message));
        }
    }

    /// <summary>
    /// The text field cuts at its own limit too, in the middle of an emoji when it stands there. An emoji is two
    /// characters, and the first one alone is not a letter.
    /// </summary>
    private static string CutToLimit(string comment)
    {
        string cut = comment.Length > ErrorReportBuilder.MaxCommentLength ? comment[..ErrorReportBuilder.MaxCommentLength] : comment;
        return cut.Length > 0 && char.IsHighSurrogate(cut[^1]) ? cut[..^1] : cut;
    }

    private void Open(string target) => ShowNotice(_explorer.Open(target) ? null : ErrorReportTexts.NotOpened(target));

    /// <summary>
    /// A report on its way keeps its place until the answer, because nothing else shows the player its number. So
    /// a clear does nothing then, and a newer error waits and takes the answer along.
    /// </summary>
    private void Show(ErrorReportDraft? draft, string? earlierStatusText = null)
    {
        if (IsSending)
        {
            _next = draft;
            return;
        }

        _draft = draft;
        _payload = null;
        Enter(draft is null ? ErrorReportState.Hidden : ErrorReportState.Ready, null);

        // After the state, because only a report that can still be sent takes a comment. "Wyślij raport" shows no
        // comment, so one typed for an earlier error must not stay.
        Comment = string.Empty;
        ShowNotice(null);
        EarlierStatusText = earlierStatusText;
        OnPropertyChanged(nameof(EarlierStatusText));
        OnPropertyChanged(nameof(IsEarlierStatusVisible));
        OnPropertyChanged(nameof(NoteText));
        OnPropertyChanged(nameof(LogText));
        OnPropertyChanged(nameof(IsLogMissing));
    }

    private void Enter(ErrorReportState state, string? statusText)
    {
        State = state;
        StatusText = statusText;
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsVisible));
        OnPropertyChanged(nameof(IsSending));
        OnPropertyChanged(nameof(IsCrashQuestionVisible));
        OnPropertyChanged(nameof(IsWindowCloseAllowed));
        OnPropertyChanged(nameof(IsChoiceVisible));
        OnPropertyChanged(nameof(IsCommentEditable));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(SendText));
        OnPropertyChanged(nameof(CloseText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(IsStatusVisible));
        SendCommand.RaiseCanExecuteChanged();
        CopyCommand.RaiseCanExecuteChanged();
    }

    private void ShowNotice(string? text)
    {
        NoticeText = text;
        OnPropertyChanged(nameof(NoticeText));
        OnPropertyChanged(nameof(IsNoticeVisible));
    }

    private void OnPropertyChanged(string propertyName) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    [LoggerMessage(Level = LogLevel.Error, Message = "Sending the error report threw instead of returning a result")]
    private static partial void LogUnexpectedFailure(ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "The error report could not be copied to the clipboard")]
    private static partial void LogCopyFailed(ILogger logger, Exception exception);
}
