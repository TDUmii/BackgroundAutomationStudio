namespace BackgroundAutomationStudio.Services;

/// <summary>Only the consumer can accept a scan. A worker that finishes after a timeout
/// or interruption must not change either the diagnosis or the playback decision.</summary>
internal sealed class VisualWaitEvidence
{
    private MatchObservation? _latest;
    private bool _valid;

    public void Observe(VisualMatchResult? frame)
    {
        _valid = frame != null;
        _latest = frame?.Observation;
    }

    public string Explain(string message)
    {
        var vi = LocalizationService.Language == "vi";
        if (!_valid) return message + (vi
            ? " Chưa nhận được khung hình hợp lệ để kiểm tra."
            : " No valid frame was available to check.");
        if (_latest == null) return message;
        return message + (vi ? " Khung hợp lệ cuối. " : " Last valid frame. ") + _latest.Describe();
    }
}
