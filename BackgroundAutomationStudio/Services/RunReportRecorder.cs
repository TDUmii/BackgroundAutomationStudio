using System.Runtime.CompilerServices;
using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

internal enum RunReportScope { Workflow, Selected, FromSelection, Check }
internal enum RunPhase { Preflight, Attach, ClientPreflight, Playback }
internal enum RunSignal { HoldStarted, WaitCompleted, VisualGatePassed, InputSubmitted, ScheduleReached, PausedMidAction, Stopped }
internal enum RunEnd { Completed, Checked, Cancelled, Failed, ScheduleReached, PausedMidAction, Interrupted, NotRun }

internal interface IRunSignalSource
{
    event Action<RunSignal>? PlaybackSignal;
}

internal sealed record RunTotals(RunEnd End, int Planned, long Started, long Submitted, long Matched,
    bool PartialInput, long ElapsedMs, int? SourceRow, int? ExpandedStep, long Omitted);

/// <summary>
/// One editor run. All events use one-based indices and elapsed time. Never retain project objects,
/// user strings or exception messages. Only the typed runner can attest to a submission or visual gate.
/// </summary>
internal sealed partial class RunReportRecorder
{
    internal const int Capacity = 300;
    private sealed record StepMarker(int Number);
    private static readonly ConditionalWeakTable<Exception, StepMarker> PreflightMarkers = new();
    private readonly object _gate = new();
    private readonly TimeProvider _clock;
    private readonly long _start;
    private readonly RunReportScope _scope;
    private readonly Engine _engine;
    private readonly TargetKind _target;
    private readonly bool _preview, _scaled;
    private readonly List<PhaseTime> _phases = new(4);
    private readonly Queue<Step> _steps = new(Capacity);
    private Slot[] _slots = [];
    private RunPhase _phase;
    private long _phaseStart, _stepStart, _started, _passed, _submitted;
    private bool _holding, _gatePassed, _boundsChecked, _partialInputPossible;
    private bool? _launched;
    private Position? _active, _planning;
    private RunEnd? _stop;
    private Snapshot? _finished;

    internal RunReportRecorder(RunReportScope scope, string? mode, WindowTarget? target, bool preview, TimeProvider? clock = null)
    {
        _scope = scope;
        _engine = mode switch
        {
            PlaybackModes.GameForeground => Engine.GameForeground,
            PlaybackModes.GameBackground => Engine.GameBackground,
            PlaybackModes.UiAutomation => Engine.UiAutomation,
            PlaybackModes.Win32Messages => Engine.Win32Messages,
            PlaybackModes.Automatic => Engine.Automatic,
            _ => Engine.Unspecified
        };
        _target = target == null ? TargetKind.None : target.IsPractice ? TargetKind.Practice : target.IsSteam ? TargetKind.Steam : TargetKind.Window;
        _preview = preview;
        _scaled = target?.ScaleToClient == true;
        _clock = clock ?? TimeProvider.System;
        _start = _clock.GetTimestamp();
    }

    internal RunTotals Totals
    {
        get
        {
            var end = Completed();
            return new(end.Status, end.PlannedSteps, end.StepsStarted, end.InputStepsSubmitted, end.VisualGatesPassed,
                end.PartialInputPossible, end.ElapsedMs, end.StoppedAt?.SourceRow, end.StoppedAt?.Step, end.OmittedSteps);
        }
    }

    internal bool IsFinished { get { lock (_gate) return _finished != null; } }
    private long Now => _clock.GetElapsedTime(_start).Ticks / TimeSpan.TicksPerMillisecond;
    private bool CheckOnly => _scope == RunReportScope.Check || _preview;

    // If expansion fails inside nested CALLs, the iterator still points at the user's original row.
    internal IEnumerable<AutomationAction> TrackRows(IEnumerable<AutomationAction> rows, int firstSourceRow = 1)
    {
        var row = firstSourceRow;
        foreach (var action in rows)
        {
            _planning = new(null, null, row++, action is CallFunctionAction, null, Kind(action));
            yield return action;
        }
        _planning = null;
    }

    // Plan.SourceRows is ordered by the root workflow. Walk it once, including skipped and selected rows.
    // No per-event IndexOf on a potentially large collection and no name-based function lookup.
    internal void SetPlan(WorkflowPlan plan, IReadOnlyList<AutomationAction> workflow)
    {
        if (IsFinished || plan.Steps.Count != plan.SourceRows.Count) return;
        var slots = new Slot[plan.Steps.Count];
        int row = 0, inCall = 0;
        for (int i = 0; i < slots.Length; i++)
        {
            var source = plan.SourceRows[i];
            while (row < workflow.Count && !ReferenceEquals(workflow[row], source)) row++;
            if (i == 0 || !ReferenceEquals(source, plan.SourceRows[i - 1])) inCall = 0;
            slots[i] = new(row < workflow.Count ? row + 1 : 0,
                source is CallFunctionAction ? ++inCall : 0, Kind(plan.Steps[i]));
        }
        lock (_gate)
        {
            if (_finished != null) return;
            _planning = null;
            _slots = slots;
        }
    }

    // Preserve the existing exception type and user-facing localized text. Export only the numeric tag.
    internal static InvalidOperationException AtStep(InvalidOperationException error, int expandedStep)
    {
        if (expandedStep > 0) PreflightMarkers.AddOrUpdate(error, new(expandedStep));
        return error;
    }

    internal void EnterPhase(RunPhase phase)
    {
        lock (_gate)
        {
            if (_finished != null || phase <= _phase || phase > RunPhase.Playback ||
                (CheckOnly && phase == RunPhase.Playback)) return;
            var now = Now;
            _phases.Add(new(_phase, _phaseStart, now - _phaseStart));
            _phaseStart = now;
            _phase = phase;
        }
    }

    internal void SteamAttached(bool launchRequested)
    {
        lock (_gate)
            if (_finished == null && _phase == RunPhase.Attach && _target == TargetKind.Steam && !CheckOnly)
                _launched = launchRequested;
    }

    internal void BoundsChecked()
    {
        lock (_gate)
            if (_finished == null && !_preview && _target != TargetKind.None &&
                _phase is RunPhase.ClientPreflight or RunPhase.Playback) _boundsChecked = true;
    }

    internal void StepStarted(long iteration, int expandedStep)
    {
        lock (_gate)
        {
            if (_finished != null || _stop != null || _phase != RunPhase.Playback || iteration <= 0 ||
                expandedStep <= 0 || expandedStep > _slots.Length) return;
            var now = Now;
            // Merely reaching another step does not tell us whether the previous input was sent.
            CloseStep(now, StepEnd.NoCompletionSignal);
            _active = Locate(iteration, expandedStep);
            _started++;
            _stepStart = now;
            _holding = _gatePassed = false;
        }
    }

    internal void Signal(RunSignal signal)
    {
        lock (_gate)
        {
            if (_finished != null || _stop != null || _phase != RunPhase.Playback) return;
            switch (signal)
            {
                case RunSignal.ScheduleReached: _stop = RunEnd.ScheduleReached; return;
                case RunSignal.PausedMidAction: _stop = RunEnd.PausedMidAction; return;
                case RunSignal.Stopped: _stop = RunEnd.Cancelled; return;
            }
            if (_active is not { } step) return;
            switch (signal)
            {
                case RunSignal.HoldStarted when IsHeldWait(step.Action):
                    _holding = true;
                    break;
                case RunSignal.WaitCompleted when step.Action == ActionKind.Wait:
                    CloseStep(Now, StepEnd.WaitCompleted);
                    break;
                case RunSignal.VisualGatePassed when IsVisual(step.Action) && !_gatePassed:
                    _gatePassed = true;
                    _passed++;
                    if (_holding)
                    {
                        _submitted++;
                        CloseStep(Now, StepEnd.InputSubmitted);
                    }
                    else if (!UsesInput(step.Action)) CloseStep(Now, StepEnd.VisualGatePassed);
                    break;
                case RunSignal.InputSubmitted when UsesInput(step.Action):
                    _submitted++;
                    CloseStep(Now, StepEnd.InputSubmitted);
                    break;
            }
        }
    }

    internal void Finish(RunEnd end, Exception? error = null, int? failedStep = null, int? failedSourceRow = null)
    {
        lock (_gate)
        {
            if (_finished != null) return;
            if (end is RunEnd.Completed or RunEnd.Checked)
                end = _stop ?? (CheckOnly ? RunEnd.Checked : _phase == RunPhase.Playback ? RunEnd.Completed : RunEnd.NotRun);
            if (end == RunEnd.Failed && error is GameInputInterruptedException interruption)
                end = interruption.ManualPause ? RunEnd.PausedMidAction : RunEnd.Interrupted;
            var now = Now;
            Position? position = _active ?? _planning;
            var invalidStep = false;
            if (end == RunEnd.Failed)
            {
                // Do not inspect exception.Data, Message or stack traces, even on third-party exceptions.
                if (error != null && PreflightMarkers.TryGetValue(error, out var marker))
                {
                    failedStep = marker.Number;
                    invalidStep = true;
                }
                if (failedStep is > 0 && failedStep <= _slots.Length)
                    position = Locate(_active?.Step == failedStep ? _active?.Iteration : null, failedStep.Value);
                else if (failedSourceRow is > 0 && failedSourceRow != position?.SourceRow)
                    position = new(null, null, failedSourceRow, false, null, ActionKind.Unknown);
            }
            CloseStep(now, end switch
            {
                RunEnd.Cancelled => StepEnd.Cancelled,
                RunEnd.ScheduleReached => StepEnd.ScheduleReached,
                RunEnd.PausedMidAction => StepEnd.PausedMidAction,
                RunEnd.Interrupted => StepEnd.Interrupted,
                RunEnd.Failed => StepEnd.Failed,
                _ => StepEnd.NoCompletionSignal
            });
            _phases.Add(new(_phase, _phaseStart, now - _phaseStart));
            _finished = new(1, _scope, _engine, _target, _preview, _scaled, _launched, _boundsChecked,
                end, now, _phase, Failure(end, error, invalidStep, position), position, _slots.Length,
                _started, _submitted, _partialInputPossible, _passed, false, _started - _steps.Count,
                _phases.ToArray(), _steps.ToArray());
            _slots = [];
            _steps.Clear();
        }
    }

    private Position Locate(long? iteration, int step)
    {
        var slot = _slots[step - 1];
        return new(iteration, step, slot.SourceRow == 0 ? null : slot.SourceRow, slot.CallStep != 0,
            slot.CallStep == 0 ? null : slot.CallStep, slot.Action);
    }

    private void CloseStep(long now, StepEnd end)
    {
        if (_active is not { } position) return;
        // A drag or text action can be stopped after some events have already been delivered.
        // A zero count of completed submissions therefore cannot prove that no input was sent.
        if (end != StepEnd.InputSubmitted && (_holding || UsesInput(position.Action) && (!IsVisual(position.Action) || _gatePassed)))
            _partialInputPossible = true;
        if (_steps.Count == Capacity) _steps.Dequeue();
        _steps.Enqueue(new(position, _stepStart, now - _stepStart, end,
            IsVisual(position.Action) ? _gatePassed : null));
        _active = null;
    }

    private Fault? Failure(RunEnd end, Exception? error, bool tagged, Position? at) => end switch
    {
        RunEnd.Interrupted => Fault.TargetInterrupted,
        RunEnd.Failed when tagged => Fault.InvalidStep,
        RunEnd.Failed when error is VisualCaptureException or TimeoutException { InnerException: VisualCaptureException }
            => Fault.CaptureUnavailable,
        RunEnd.Failed when _phase == RunPhase.Attach =>
            error is TimeoutException ? Fault.AttachTimeout : Fault.AttachFailed,
        RunEnd.Failed when _phase == RunPhase.Preflight => Fault.PreflightFailed,
        RunEnd.Failed when _phase == RunPhase.ClientPreflight => Fault.ClientPreflightFailed,
        RunEnd.Failed when error is TimeoutException && at is { } step && IsVisual(step.Action) => Fault.VisualTimeout,
        RunEnd.Failed => Fault.PlaybackFailed,
        _ => null
    };
}
