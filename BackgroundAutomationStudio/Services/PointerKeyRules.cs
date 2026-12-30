using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal static class PointerKeyRules
{
    // Larger than every distinct key name in the vocabulary joined with '+'.
    internal const int MaxChordCharacters = 2048;

    internal static ushort[] Resolve(string? name)
    {
        if (name == null) return [];
        if (name.Length > MaxChordCharacters || !KeyNames.TryResolve(name, out var keys))
            throw Invalid("Invalid or duplicate game pointer keys.", "Phím kết hợp với chuột không hợp lệ hoặc bị trùng.");
        for (var index = 0; index < keys.Length; index++) keys[index] = KeyNames.PhysicalKey(keys[index]);
        return keys;
    }

    internal static void Validate(GamePointerAction action, CancellationToken token, string? playbackMode = null)
    {
        if (action.ContinueKeys && action.HeldKeys == null)
            throw Invalid("A continued pointer step needs initial keys.", "Bước chuột nối tiếp cần có phím giữ ban đầu.");
        if (!action.HasGameGesture) return;
        if (action is DragAction { HasWaypoints: true } path)
        {
            if (playbackMode != null && !PlaybackModes.IsGame(playbackMode))
                throw Invalid("Timed drag paths require a game engine.", "Hãy chọn chế độ game để phát đường kéo theo thời gian.");
            DragPath.Validate(path, token);
        }
        if (!action.HasKeyGesture) return;
        if (playbackMode != null && !PlaybackModes.IsGame(playbackMode))
            throw Invalid("Combined keys and pointer actions require a game engine.", "Hãy chọn chế độ game để kết hợp phím với chuột.");
        var keys = Resolve(action.HeldKeys);
        if (action is not DragAction { KeyChanges: { } changes } drag) return;
        if (changes.Count > ProjectIntegrity.MaximumActions)
            throw Invalid("Too many key changes in one drag.", "Có quá nhiều lần đổi phím trong một lần kéo.");
        var previous = 0;
        foreach (var change in changes)
        {
            token.ThrowIfCancellationRequested();
            if (change == null || change.AtMilliseconds <= previous || change.AtMilliseconds >= drag.Milliseconds)
                throw Invalid("Drag key times must increase strictly between button down and button up.",
                    "Mốc đổi phím phải tăng dần, sau khi nhấn và trước khi thả chuột.");
            var next = Resolve(change.Keys);
            if (Same(keys, next))
                throw Invalid("Each drag key change must change the set of held keys.",
                    "Mỗi mốc đổi phím khi kéo phải thay đổi tổ hợp đang giữ.");
            keys = next;
            previous = change.AtMilliseconds;
        }
    }

    internal static bool Same(ushort[] a, ushort[] b)
    {
        if (a.Length != b.Length) return false;
        foreach (var key in a) if (!b.AsSpan().Contains(key)) return false;
        return true;
    }

    internal static bool Share(ushort[] a, ushort[] b)
    {
        foreach (var key in a) if (b.AsSpan().Contains(key)) return true;
        return false;
    }
    private static InvalidOperationException Invalid(string en, string vi) =>
        new(LocalizationService.Language == "vi" ? vi : en);
}
