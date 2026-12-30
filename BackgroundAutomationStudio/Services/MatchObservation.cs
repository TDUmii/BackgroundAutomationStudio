using System.Globalization;

namespace BackgroundAutomationStudio.Services;

/// <summary>
/// Evidence from a single usable frame and its effective scan parameters. No pixels, keys, target
/// details or click coordinates. A candidate can exist below threshold. Only a Found result can act.
/// </summary>
public sealed record MatchObservation
{
    public int? LargestGroupPixels { get; }
    public int? TotalMatchingPixels { get; }
    public int? RequiredPixels { get; }

    /// <summary>Highest evaluated similarity in [0,1], or null when no patch could be scored.</summary>
    public double? BestSimilarity { get; }
    public double? RequiredSimilarity { get; }

    public bool HasCandidate => LargestGroupPixels > 0 || BestSimilarity.HasValue;
    public bool MeetsThreshold => LargestGroupPixels >= RequiredPixels || BestSimilarity >= RequiredSimilarity;

    private MatchObservation(int largest, int total, int required) =>
        (LargestGroupPixels, TotalMatchingPixels, RequiredPixels) = (largest, total, required);

    private MatchObservation(double? best, double required) =>
        (BestSimilarity, RequiredSimilarity) = (best, required);

    internal static MatchObservation Color(int largest, int total, int required) => new(largest, total, required);
    internal static MatchObservation Image(double? best, double required) => new(best, required);

    public static string Describe(VisualMatchResult? result, string? language = null) =>
        result?.Observation?.Describe(language) ?? string.Empty;

    public string Describe(string? language = null)
    {
        var vi = string.Equals(language ?? LocalizationService.Language, "vi", StringComparison.OrdinalIgnoreCase);
        var culture = CultureInfo.GetCultureInfo(vi ? "vi-VN" : "en-US");
        if (RequiredPixels is { } pixels)
        {
            var largest = LargestGroupPixels!.Value.ToString("N0", culture);
            var total = TotalMatchingPixels!.Value.ToString("N0", culture);
            var need = pixels.ToString("N0", culture);
            return vi
                ? $"Nhóm liền nhau lớn nhất {largest} điểm · Cần {need} · Tổng khớp {total}"
                : $"Largest connected group {largest} px · Need {need} · Total matching {total}";
        }

        var threshold = RequiredSimilarity!.Value;
        var nearestInteger = Math.Round(threshold * 100);
        var requiredPercent = nearestInteger / 100 == threshold ? nearestInteger : threshold * 100;
        var required = requiredPercent.ToString("R", culture) + "%";
        if (BestSimilarity is not { } score)
            return vi ? $"Không có vùng ảnh để chấm điểm · Cần {required}"
                : $"No scored image candidate · Need {required}";

        // Keep one decimal for ordinary scores. Increase precision near the boundary so a
        // rejected 89.999% is never shown as a passing 90.0%. Compare unrounded values.
        var shown = FormatScore(score, threshold, requiredPercent, required, culture);
        return vi ? $"Độ khớp tốt nhất {shown} · Cần {required}" : $"Best similarity {shown} · Need {required}";
    }

    private static string FormatScore(double score, double threshold, double requiredPercent, string required, CultureInfo culture)
    {
        for (var decimals = 1; decimals <= 4; decimals++)
        {
            var rounded = Math.Round(score * 100, decimals, MidpointRounding.AwayFromZero);
            if ((rounded >= requiredPercent) == (score >= threshold))
                return rounded.ToString("0.0###", culture) + "%";
        }
        return (score >= threshold ? "≥" : "<") + required;
    }
}
