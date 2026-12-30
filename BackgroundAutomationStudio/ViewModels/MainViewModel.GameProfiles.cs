using System.Windows.Input;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

public sealed partial class MainViewModel
{
    public ICommand OpenGameExampleCommand { get; }
    public ICommand UseGameModeCommand { get; }
    private bool _exampleOpen;
    public bool ExampleOpen { get => _exampleOpen; private set => SetProperty(ref _exampleOpen, value); }
    public bool CanChooseTarget => IsIdle && CanConnect && !GameLocked && !IsPractice;
    public bool GameLocked
    {
        get => Project.GameLock != null;
        set
        {
            if (value == GameLocked || !CanChangeGameLock) return;
            Project.GameLock = value ? new GameLock(Project.Target!.SteamAppId!.Value, ActiveMode) : null;
            if (!value) ExampleOpen = false;
            MarkModified();
            NotifyGameProfile();
            RaiseCommandStates();
        }
    }

    public bool CanChangeGameLock => IsIdle && IsSteamTarget && (GameLocked || PlaybackModes.IsGame(ActiveMode));
    public bool GameModeMatches => IsPractice ? PlaybackModes.IsGame(ActiveMode) :
        Project.GameLock?.Matches(Project.Target, ActiveMode) != false;
    public bool OfferGameMode => (IsSteamTarget || IsPractice) && !IsPreview && (!GameModeMatches || !PlaybackModes.IsGame(ActiveMode));
    public string GameLockLabel => Project.GameLock is { } guard
        ? L($"Locked to Steam {guard.AppId}, mode {PlaybackModes.GetIndex(guard.Mode)}",
            $"Đã ghim Steam {guard.AppId}, chế độ {PlaybackModes.GetIndex(guard.Mode)}")
        : L("Lock this game and mode", "Ghim game và chế độ này");

    private string SuggestedGameMode => IsPractice ? PlaybackModes.GameBackground :
        Project.GameLock?.Mode ?? PlaybackModes.GameForeground;
    public string UseGameModeLabel => SuggestedGameMode == PlaybackModes.GameBackground
        ? L("Use background mode (3)", "Dùng chế độ nền (3)")
        : L("Use foreground mode (2)", "Dùng chế độ phía trước (2)");
    private string GameModeMismatchHint => IsPractice
        ? L("Choose mode 2 or 3 for the practice room.", "Chọn chế độ 2 hoặc 3 cho phòng tập.") : L(
        $"This project requires '{LocalizationService.Get(PlaybackModes.GetResourceKey(SuggestedGameMode))}'. Choose it to enable playback.",
        $"Dự án yêu cầu chế độ “{LocalizationService.Get(PlaybackModes.GetResourceKey(SuggestedGameMode))}”. Hãy chọn chế độ này để chạy.");

    private void NotifyGameProfile()
    {
        OnPropertyChanged(nameof(GameLocked));
        OnPropertyChanged(nameof(GameLockLabel));
        OnPropertyChanged(nameof(GameModeMatches));
        OnPropertyChanged(nameof(ModeHint));
        OnPropertyChanged(nameof(OfferGameMode));
        OnPropertyChanged(nameof(UseGameModeLabel));
    }

    internal async Task OpenGameExampleAsync()
    {
        if (!IsIdle || !await ConfirmContinueAsync() || !IsIdle) return;
        try
        {
            var example = StudioExamples.PicoParkClassic(EditorLanguage);
            LoadEditor(example, null);
            ExampleOpen = true;
            StatusText = LocalizationService.Get("ExampleLoaded");
        }
        catch (Exception error)
        {
            _dialogs.Error(LocalizationService.Get("SteamExample"), error.Message);
        }
    }
}
