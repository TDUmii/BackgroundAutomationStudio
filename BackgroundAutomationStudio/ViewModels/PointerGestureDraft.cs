using System.Collections.ObjectModel;
using System.Globalization;
using BackgroundAutomationStudio.Infrastructure;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

/// <summary>The editor keeps incomplete text away from the live action until the whole timeline is valid.</summary>
internal sealed class PointerGestureDraft : ObservableObject
{
    internal sealed class Change(string time, string keys)
    {
        public string Time { get; set; } = time;
        public string Keys { get; set; } = keys;
    }

    private string _keys;
    private bool _continueKeys;
    public bool SupportsChanges { get; }
    public ObservableCollection<Change> Changes { get; }
    public string Keys
    {
        get => _keys;
        set
        {
            if (!SetProperty(ref _keys, value)) return;
            OnPropertyChanged(nameof(CanContinue));
            if (!CanContinue) ContinueKeys = false;
        }
    }
    public bool CanContinue => !string.IsNullOrWhiteSpace(Keys);
    public bool ContinueKeys { get => _continueKeys; set => SetProperty(ref _continueKeys, value); }

    public PointerGestureDraft(GamePointerAction action)
    {
        _keys = action.HeldKeys ?? "";
        _continueKeys = action.ContinueKeys;
        SupportsChanges = action is DragAction;
        Changes = action is DragAction { KeyChanges: { } values }
            ? new(values.Select(change => new Change(change.AtMilliseconds.ToString(CultureInfo.InvariantCulture), change.Keys ?? "NONE"))) : [];
    }

    internal Change Add(int duration)
    {
        if (!SupportsChanges || Changes.Count >= ProjectIntegrity.MaximumActions)
            throw new InvalidOperationException(L("No more key changes can be added.", "Không thể thêm mốc đổi phím."));
        var start = 0;
        if (Changes.Count != 0 && !ParseTime(Changes[^1].Time, out start)) start = -1;
        var time = start >= 0 && start < duration - 1
            ? (start + (duration - start) / 2).ToString(CultureInfo.InvariantCulture) : "";
        var row = new Change(time, "");
        Changes.Add(row);
        return row;
    }

    internal bool Apply(GamePointerAction target, out string message, out int row)
    {
        message = "";
        row = -1;
        try
        {
            var initial = string.IsNullOrWhiteSpace(Keys) ? null : Normalize(Keys);
            var held = PointerKeyRules.Resolve(initial);
            if (ContinueKeys && initial == null)
                throw new InvalidOperationException(L("Enter initial keys to continue a hold.", "Hãy nhập phím ban đầu để nối bước."));
            if (Changes.Count != 0 && target is not DragAction)
                throw new InvalidOperationException(L("Only a drag can change keys.", "Chỉ có thể đổi phím trong lúc kéo."));
            if (Changes.Count > ProjectIntegrity.MaximumActions)
                throw new InvalidOperationException(L("Too many changes.", "Có quá nhiều lần đổi phím."));
            var next = new List<DragKeyChange>(Changes.Count);
            var previous = 0;
            foreach (var change in Changes)
            {
                row++;
                if (!ParseTime(change.Time, out var time) || time <= previous || time >= ((DragAction)target).Milliseconds)
                    throw new InvalidOperationException(L("Times must increase and stay between the start and end of the drag.",
                        "Thời điểm phải tăng dần, sau lúc nhấn và trước lúc thả chuột."));
                var keys = change.Keys.Trim().Equals("NONE", StringComparison.OrdinalIgnoreCase) ? null : Normalize(change.Keys);
                var current = PointerKeyRules.Resolve(keys);
                if (PointerKeyRules.Same(held, current))
                    throw new InvalidOperationException(L("The keys are unchanged. Enter a new combination or remove this row.",
                        "Tổ hợp chưa thay đổi. Hãy nhập tổ hợp khác hoặc xóa dòng này."));
                next.Add(new(time, keys));
                previous = time;
                held = current;
            }
            target.HeldKeys = initial;
            target.ContinueKeys = ContinueKeys;
            if (target is DragAction drag) drag.KeyChanges = next;
            return true;
        }
        catch (InvalidOperationException error)
        {
            message = (row < 0 ? "" : L($"Key change {row + 1}. ", $"Mốc đổi phím {row + 1}. ")) + error.Message;
            return false;
        }
    }

    private static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > PointerKeyRules.MaxChordCharacters || !KeyNames.IsSupported(value))
            throw new InvalidOperationException(L("Enter a key combination such as SHIFT+W.", "Nhập tổ hợp hợp lệ, ví dụ SHIFT+W."));
        return KeyNames.NormalizeChord(value);
    }

    private static bool ParseTime(string value, out int ms) =>
        int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out ms) && ms > 0;
    private static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
}
