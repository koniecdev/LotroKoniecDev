using System.ComponentModel;

namespace LotroKoniecDev.DesktopApp.Presentation.ViewModels;

/// <summary>
/// The question above „Graj” when Windows protects the game folder (#1707): the whole folder, only the text
/// file, or not now. No run is going while it asks, so the player can close the app, and Windows can shut
/// down.
/// </summary>
/// <remarks>Used from the UI thread only.</remarks>
public sealed class GameFolderAccessViewModel : INotifyPropertyChanged
{
    private TaskCompletionSource<GameFolderAccessAnswer>? _question;

    public event PropertyChangedEventHandler? PropertyChanged;

    public bool IsPanelVisible => _question is not null;

    public string? QuestionText { get; private set; }

    public string WholeFolderNote { get; } = GameFolderAccessTexts.WholeFolderNote;

    public string GameFileOnlyNote { get; } = GameFolderAccessTexts.GameFileOnlyNote;

    public DelegateCommand AllowWholeFolderCommand { get; }

    public DelegateCommand AllowGameFileOnlyCommand { get; }

    public DelegateCommand NotNowCommand { get; }

    /// <summary>Shows the question. The task ends with the answer, or never, when the player closes the app instead.</summary>
    public Task<GameFolderAccessAnswer> AskAsync(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        _question = new TaskCompletionSource<GameFolderAccessAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
        QuestionText = GameFolderAccessTexts.Question(folder);
        OnPanelChanged();
        return _question.Task;
    }

    public void Withdraw() => Answer(GameFolderAccessAnswer.Withdrawn);

    public GameFolderAccessViewModel()
    {
        AllowWholeFolderCommand = new DelegateCommand(() => Answer(GameFolderAccessAnswer.WholeFolder), () => IsPanelVisible);
        AllowGameFileOnlyCommand = new DelegateCommand(() => Answer(GameFolderAccessAnswer.GameFileOnly), () => IsPanelVisible);
        NotNowCommand = new DelegateCommand(() => Answer(GameFolderAccessAnswer.NotNow), () => IsPanelVisible);
    }

    private void Answer(GameFolderAccessAnswer answer)
    {
        if (_question is not { } question)
        {
            return;
        }

        _question = null;
        QuestionText = null;
        OnPanelChanged();
        question.SetResult(answer);
    }

    private void OnPanelChanged()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsPanelVisible)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(QuestionText)));
        AllowWholeFolderCommand.RaiseCanExecuteChanged();
        AllowGameFileOnlyCommand.RaiseCanExecuteChanged();
        NotNowCommand.RaiseCanExecuteChanged();
    }
}
