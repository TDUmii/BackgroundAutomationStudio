using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal static class VisualConfirmation
{
    internal const int Maximum = 5;

    internal static void Validate(AutomationAction action)
    {
        if (action is not VisualScanAction step || step.Confirmations == 1) return;
        if (step.Confirmations is < 1 or > Maximum)
            throw new InvalidOperationException(L("Choose 1 to 5 consecutive checks.",
                "Chọn từ 1 đến 5 lần kiểm tra liên tiếp."));
        if (step is IVisualKeyWait { HoldKeys: not null })
            throw new InvalidOperationException(L(
                "Choose 1 check when holding keys so the first match releases them immediately.",
                "Chọn 1 lần kiểm tra khi giữ phím để nhả phím ngay lần đầu đạt điều kiện."));
        var gap = (long)(step.Confirmations - 1) * step.PollIntervalMilliseconds;
        if (step.TimeoutMilliseconds <= gap)
            throw new InvalidOperationException(L(
                $"For {step.Confirmations} checks, set a timeout longer than {gap} ms. Allow extra time to capture each frame.",
                $"Với {step.Confirmations} lần kiểm tra, hãy đặt thời gian chờ trên {gap} ms. Cần thêm thời gian để chụp từng khung hình."));
    }

    private static string L(string en, string vi) => LocalizationService.Language == "vi" ? vi : en;
}
