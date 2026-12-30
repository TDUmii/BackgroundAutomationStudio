using System.ComponentModel;
using System.Windows.Input;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

public sealed partial class MainViewModel
{
    private string _findText = "";
    private WorkflowFind.Result _findResult = new([]);
    private CancellationTokenSource? _findRequest;
    private int _queuedFindMoves;
    private RelayCommand? _findNext, _findPrevious;

    public string FindText
    {
        get => _findText;
        set
        {
            if (!SetProperty(ref _findText, value ?? "")) return;
            PropertyChanged -= OnFindSourceChanged;
            if (_findText.Length != 0) PropertyChanged += OnFindSourceChanged;
            RefreshFind();
        }
    }

    public bool IsFinding => _findRequest != null;
    public string FindStatus
    {
        get
        {
            if (string.IsNullOrWhiteSpace(FindText)) return "";
            if (IsFinding) return L("Searching…", "Đang tìm…");
            if (Actions.Count == 0) return L("No steps", "Chưa có bước");
            if (_findResult.InvalidRow) return L($"Use #1–#{Actions.Count}", $"Nhập #1–#{Actions.Count}");
            var rows = _findResult.Rows;
            if (rows.Length == 0) return L("No matches", "Không tìm thấy");
            var selected = SelectedAction == null ? -1 : Actions.IndexOf(SelectedAction);
            var position = Array.BinarySearch(rows, selected);
            return position >= 0 ? $"{position + 1}/{rows.Length} · #{selected + 1}"
                : L(rows.Length == 1 ? "1 match" : $"{rows.Length} matches", $"{rows.Length} kết quả");
        }
    }

    public ICommand FindNextCommand => _findNext ??= new RelayCommand(_ => MoveFind(1), _ => CanMoveFind);
    public ICommand FindPreviousCommand => _findPrevious ??= new RelayCommand(_ => MoveFind(-1), _ => CanMoveFind);
    public event EventHandler<AutomationAction>? FindResultSelected;
    public void ClearFind() => FindText = "";

    private bool CanMoveFind => IsIdle && (IsFinding || _findResult.Rows.Length != 0);

    // Existing editor notifications cover inline changes, script edits, reorders,
    // recording, function renames and undo/redo. No extra handler on each of 200K rows.
    private void OnFindSourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(Project):
                ClearFind();
                break;
            case nameof(Actions) or nameof(ScriptText) or nameof(Functions):
                RefreshFind();
                break;
            case nameof(SelectedAction):
                _queuedFindMoves = 0;
                OnPropertyChanged(nameof(FindStatus));
                break;
            case nameof(EditorLanguage):
                OnPropertyChanged(nameof(FindStatus));
                break;
            case nameof(IsIdle):
                if (!IsIdle) _queuedFindMoves = 0;
                RaiseFindCommands();
                break;
        }
    }

    private void RefreshFind()
    {
        var previous = _findRequest;
        _findRequest = null;
        previous?.Cancel();
        _queuedFindMoves = 0;
        _findResult = new([]);
        if (!string.IsNullOrWhiteSpace(FindText))
        {
            _findRequest = new CancellationTokenSource();
            _ = SearchWorkflowAsync(FindText, _findRequest);
        }
        NotifyFind();
    }

    private async Task SearchWorkflowAsync(string query, CancellationTokenSource request)
    {
        using (request)
        {
            var token = request.Token;
            try
            {
                await Task.Delay(100, token);
                token.ThrowIfCancellationRequested();
                // Copy only row references on the dispatcher. The worker reads plain
                // strings and immutable key changes, never an observable collection.
                var rows = Actions.ToArray();
                var functions = Functions.ToArray();
                var result = await Task.Run(() => WorkflowFind.Search(query, rows, functions, token), token);
                if (ReferenceEquals(request, _findRequest) && !token.IsCancellationRequested)
                    _findResult = result;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            finally
            {
                if (ReferenceEquals(request, _findRequest))
                {
                    _findRequest = null;
                    var moves = _queuedFindMoves;
                    _queuedFindMoves = 0;
                    if (moves != 0 && !token.IsCancellationRequested) MoveFind(moves);
                    NotifyFind();
                }
            }
        }
    }

    private void MoveFind(int steps)
    {
        if (!CanMoveFind) return;
        if (IsFinding)
        {
            // Enter immediately after typing should navigate the new results.
            _queuedFindMoves += steps;
            return;
        }
        var selected = SelectedAction == null ? -1 : Actions.IndexOf(SelectedAction);
        var row = _findResult.Move(selected, steps);
        if (row < 0 || row >= Actions.Count) return;
        var action = Actions[row];
        SelectedAction = action;
        FindResultSelected?.Invoke(this, action);
    }

    private void NotifyFind()
    {
        OnPropertyChanged(nameof(IsFinding));
        OnPropertyChanged(nameof(FindStatus));
        RaiseFindCommands();
    }

    private void RaiseFindCommands()
    {
        _findNext?.RaiseCanExecuteChanged();
        _findPrevious?.RaiseCanExecuteChanged();
    }
}
