using System.Globalization;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;

namespace BackgroundAutomationStudio.ViewModels;

public sealed partial class MainViewModel
{
    // An unfinished edit such as "12:" must not silently start the previous schedule.
    private string? _scheduleDraft;

    public string ScheduleLabel => LocalizationService.Get(RepeatMode switch
    {
        RepeatModes.Duration => "DurationMinutes",
        RepeatModes.UntilTime => "StopAtTime",
        _ => "RepeatCount"
    });

    public string ScheduleValue
    {
        get => _scheduleDraft ?? RepeatMode switch
        {
            RepeatModes.Duration => RepeatDurationMinutes.ToString(CultureInfo.InvariantCulture),
            RepeatModes.UntilTime => StopAtTime,
            RepeatModes.Infinite => string.Empty,
            _ => RepeatCount.ToString(CultureInfo.InvariantCulture)
        };
        set
        {
            if (!IsIdle || RepeatMode == RepeatModes.Infinite || ScheduleValue == value) return;
            _scheduleDraft = value ?? string.Empty;
            if (TryReadSchedule(out var number, out var time))
            {
                switch (RepeatMode)
                {
                    case RepeatModes.Duration: Project.RepeatDurationMinutes = number; break;
                    case RepeatModes.UntilTime: Project.StopAtTime = time; break;
                    default: Project.RepeatCount = number; break;
                }
            }
            MarkModified();
            NotifyScheduleDraft();
        }
    }

    public string ScheduleError => TryReadSchedule(out _, out _) ? string.Empty : RepeatMode switch
    {
        RepeatModes.UntilTime => L("Use a time between 00:00 and 23:59.", "Nhập giờ từ 00:00 đến 23:59."),
        RepeatModes.Duration => L("Enter 1 to 10,080 whole minutes.", "Nhập số phút nguyên từ 1 đến 10.080."),
        _ => L("Enter a whole number from 1 to 1,000,000.", "Nhập số nguyên từ 1 đến 1.000.000.")
    };

    private bool TryReadSchedule(out int number, out string time)
    {
        number = 0;
        time = string.Empty;
        if (RepeatMode == RepeatModes.Infinite) return true;
        var draft = ScheduleValue.Trim();
        if (RepeatMode != RepeatModes.UntilTime)
            return int.TryParse(draft, NumberStyles.None, CultureInfo.InvariantCulture, out number) &&
                number >= 1 && number <= (RepeatMode == RepeatModes.Duration ? 10_080 : 1_000_000);
        if (!TimeSpan.TryParseExact(draft, [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out var parsed) ||
            parsed < TimeSpan.Zero || parsed >= TimeSpan.FromDays(1)) return false;
        time = parsed.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        return true;
    }

    private void ResetScheduleDraft()
    {
        _scheduleDraft = null;
        NotifyScheduleDraft();
    }

    private void NotifyScheduleDraft()
    {
        OnPropertyChanged(nameof(ScheduleValue));
        OnPropertyChanged(nameof(ScheduleError));
        OnPropertyChanged(nameof(ScheduleLabel));
        RaiseCommandStates();
    }
}
