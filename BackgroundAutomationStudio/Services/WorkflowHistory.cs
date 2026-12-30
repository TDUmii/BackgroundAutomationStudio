using BackgroundAutomationStudio.Models;

namespace BackgroundAutomationStudio.Services;

public sealed record WorkflowSnapshot(IReadOnlyList<AutomationAction> Actions, IReadOnlyList<AutomationFunction> Functions);

/// <summary>
/// Stores detached action values. Consecutive edits share unchanged steps, including the
/// original embedded bytes of image templates, without serializing paths and PNGs to Base64.
/// Only a fresh deep copy is ever returned to the editor.
/// </summary>
public sealed class WorkflowHistory
{
    private const int MaximumEntries = 100;
    private readonly long _byteBudget;
    private readonly LinkedList<State> _timeline = new();
    private LinkedListNode<State> _current;
    internal long RetainedBytes { get; private set; }

    public WorkflowHistory() : this(64L * 1024 * 1024) { }

    internal WorkflowHistory(long byteBudget)
    {
        _byteBudget = byteBudget;
        _current = _timeline.AddFirst(new State([], []));
        Retain(_current.Value, 1);
    }

    public bool CanUndo => _current.Previous != null;
    public bool CanRedo => _current.Next != null;
    public void Reset(IEnumerable<AutomationAction> actions) => Reset(actions, []);
    public void Reset(AutomationProject project) => Reset(project.Actions, project.Functions);
    public bool Capture(IEnumerable<AutomationAction> actions) => Capture(actions, []);
    public bool Capture(AutomationProject project) => Capture(project.Actions, project.Functions);

    private void Reset(IEnumerable<AutomationAction> actions, IEnumerable<AutomationFunction> functions)
    {
        var initial = Freeze(actions, functions, null);
        _timeline.Clear();
        RetainedBytes = 0;
        _current = _timeline.AddFirst(initial);
        Retain(initial, 1);
    }

    private bool Capture(IEnumerable<AutomationAction> actions, IEnumerable<AutomationFunction> functions)
    {
        var next = Freeze(actions, functions, _current.Value);
        if (ReferenceEquals(next, _current.Value)) return false;
        while (_current.Next != null) Remove(_timeline.Last!);
        _current = _timeline.AddLast(next);
        Retain(next, 1);
        // Preserve the current state even when one large workflow alone exceeds the budget.
        while (_timeline.Count > 1 && (_timeline.Count > MaximumEntries + 1 || RetainedBytes > _byteBudget))
            Remove(_timeline.First!);
        return true;
    }

    public bool TryUndo(out IReadOnlyList<AutomationAction> actions)
    {
        var moved = TryUndoProject(out var snapshot);
        actions = snapshot.Actions;
        return moved;
    }

    public bool TryRedo(out IReadOnlyList<AutomationAction> actions)
    {
        var moved = TryRedoProject(out var snapshot);
        actions = snapshot.Actions;
        return moved;
    }

    public bool TryUndoProject(out WorkflowSnapshot snapshot) => Move(_current.Previous, out snapshot);
    public bool TryRedoProject(out WorkflowSnapshot snapshot) => Move(_current.Next, out snapshot);

    private bool Move(LinkedListNode<State>? destination, out WorkflowSnapshot snapshot)
    {
        if (destination == null) { snapshot = new([], []); return false; }
        var state = destination.Value;
        snapshot = new(state.Steps.Select(step => Copy(step.Value)).ToArray(),
            state.Functions.Select(function => new AutomationFunction
            {
                Id = function.Id, Name = function.Name,
                Actions = new(function.Steps.Select(step => Copy(step.Value)))
            }).ToArray());
        _current = destination;
        return true;
    }

    private static State Freeze(IEnumerable<AutomationAction> actions, IEnumerable<AutomationFunction> functions, State? previous)
    {
        var steps = FreezeSteps(actions, previous?.Steps);
        var definitions = new List<Definition>();
        foreach (var function in functions)
        {
            var prior = previous != null && definitions.Count < previous.Functions.Length ? previous.Functions[definitions.Count] : null;
            var body = FreezeSteps(function.Actions, prior?.Steps);
            definitions.Add(prior != null && prior.Id == function.Id && prior.Name == function.Name && prior.Steps == body
                ? prior : new Definition(function.Id, function.Name, body));
        }
        if (previous != null && steps == previous.Steps && definitions.SequenceEqual(previous.Functions)) return previous;
        return new State(steps, definitions.ToArray());
    }

    private static Step[] FreezeSteps(IEnumerable<AutomationAction> source, Step[]? previous)
    {
        // Lazily allocate on the first change. A transient selection/highlight refresh needs
        // neither new step instances nor a large temporary array for a recorded pointer path.
        List<Step>? result = null;
        Dictionary<Guid, Step>? byId = null;
        var index = 0;
        foreach (var action in source)
        {
            var prior = previous != null && index < previous.Length ? previous[index] : null;
            if (prior != null && Same(action, prior.Value))
            {
                result?.Add(prior);
            }
            else
            {
                result ??= StartCopy(previous, index);
                if (byId == null && previous != null && prior != null && prior.Value.Id != action.Id)
                {
                    byId = new(previous.Length);
                    foreach (var step in previous) byId.TryAdd(step.Value.Id, step);
                }
                var moved = byId?.GetValueOrDefault(action.Id);
                result.Add(moved != null && moved != prior && Same(action, moved.Value) ? moved : new Step(Copy(action)));
            }
            index++;
        }
        if (result != null) return result.ToArray();
        if (previous == null) return [];
        return index == previous.Length ? previous : previous[..index];
    }

    private static List<Step> StartCopy(Step[]? previous, int count)
    {
        var copy = new List<Step>(previous?.Length ?? 0);
        if (previous != null) for (var i = 0; i < count; i++) copy.Add(previous[i]);
        return copy;
    }

    private static AutomationAction Copy(AutomationAction source)
    {
        var copy = source.Clone();
        copy.Id = source.Id;
        // The editor's drop-down catalog is transient and may retain the entire live project.
        if (copy is CallFunctionAction call) call.AvailableFunctions = [];
        return copy;
    }

    private void Remove(LinkedListNode<State> node)
    {
        Retain(node.Value, -1);
        _timeline.Remove(node);
    }

    private void Retain(State state, int delta)
    {
        // Charge reference arrays per revision and payload only once when steps are shared.
        RetainedBytes += delta * (96L + IntPtr.Size * (long)state.Functions.Length);
        CountSteps(state.Steps);
        foreach (var function in state.Functions)
        {
            RetainedBytes += delta * (80L + 2L * function.Name.Length);
            CountSteps(function.Steps);
        }
        void CountSteps(Step[] steps)
        {
            RetainedBytes += delta * (24L + IntPtr.Size * (long)steps.Length);
            foreach (var step in steps)
            {
                step.References += delta;
                if (step.References == (delta == 1 ? 1 : 0)) RetainedBytes += delta * step.Bytes;
            }
        }
    }

    private sealed record State(Step[] Steps, Definition[] Functions);
    private sealed record Definition(Guid Id, string Name, Step[] Steps);
    private sealed class Step(AutomationAction value)
    {
        public readonly AutomationAction Value = value;
        public int References;
        public readonly long Bytes = 192L + 2L * value.Note.Length + 2L * ((value as IVisualKeyWait)?.HoldKeys?.Length ?? 0) + (value switch
        {
            ImageScanAction image => image.TemplatePng.LongLength + 2L * image.TemplateName.Length,
            TypeTextAction text => 2L * text.Text.Length,
            CallFunctionAction call => 2L * call.FunctionName.Length,
            KeyPressAction key => 2L * key.KeyName.Length,
            KeyHoldAction hold => 2L * hold.KeyName.Length,
            GamePointerAction pointer => 2L * (pointer.HeldKeys?.Length ?? 0) +
                (pointer is DragAction { Waypoints: { } points } ? 40L * points.Count : 0L) +
                (pointer is DragAction { KeyChanges: { } changes } ? changes.Sum(c => 40L + 2L * (c.Keys?.Length ?? 0)) : 0L),
            ColorScanAction color => 2L * color.ColorHex.Length,
            _ => 0L
        });
    }

    private static bool Same(AutomationAction left, AutomationAction right)
    {
        if (left.Id != right.Id || left.GetType() != right.GetType() || left.Enabled != right.Enabled ||
            left.DelayBefore != right.DelayBefore || left.Note != right.Note) return false;
        if (left is VisualScanAction visual && right is VisualScanAction compared &&
            visual.Confirmations != compared.Confirmations) return false;
        if (left is GamePointerAction pointer && right is GamePointerAction other &&
            (pointer.HeldKeys != other.HeldKeys || pointer.ContinueKeys != other.ContinueKeys)) return false;
        return (left, right) switch
        {
            (ScrollAction a, ScrollAction b) => a.ClientX == b.ClientX && a.ClientY == b.ClientY && a.Delta == b.Delta,
            (PointerAction a, PointerAction b) => a.ClientX == b.ClientX && a.ClientY == b.ClientY,
            (DragAction a, DragAction b) => a.StartX == b.StartX && a.StartY == b.StartY && a.EndX == b.EndX &&
                a.EndY == b.EndY && a.Milliseconds == b.Milliseconds && (a.KeyChanges ?? []).SequenceEqual(b.KeyChanges ?? []) &&
                (a.Waypoints ?? []).SequenceEqual(b.Waypoints ?? []),
            (WaitAction a, WaitAction b) => a.Milliseconds == b.Milliseconds,
            (KeyPressAction a, KeyPressAction b) => a.KeyName == b.KeyName,
            (KeyHoldAction a, KeyHoldAction b) => a.KeyName == b.KeyName && a.Milliseconds == b.Milliseconds && a.ContinueKeys == b.ContinueKeys,
            (TypeTextAction a, TypeTextAction b) => a.Text == b.Text,
            (CallFunctionAction a, CallFunctionAction b) => a.FunctionId == b.FunctionId && a.FunctionName == b.FunctionName,
            (ImageScanAction a, ImageScanAction b) => a.TemplateName == b.TemplateName && a.SimilarityPercent == b.SimilarityPercent &&
                a.TimeoutMilliseconds == b.TimeoutMilliseconds && a.PollIntervalMilliseconds == b.PollIntervalMilliseconds &&
                a.RegionX == b.RegionX && a.RegionY == b.RegionY && a.RegionWidth == b.RegionWidth && a.RegionHeight == b.RegionHeight &&
                SameMatchBehavior(a, b) && a.TemplatePng.AsSpan().SequenceEqual(b.TemplatePng),
            (ColorScanAction a, ColorScanAction b) => a.ColorHex == b.ColorHex && a.Tolerance == b.Tolerance && a.MinimumPixels == b.MinimumPixels &&
                a.TimeoutMilliseconds == b.TimeoutMilliseconds && a.PollIntervalMilliseconds == b.PollIntervalMilliseconds &&
                a.RegionX == b.RegionX && a.RegionY == b.RegionY && a.RegionWidth == b.RegionWidth && a.RegionHeight == b.RegionHeight &&
                SameMatchBehavior(a, b),
            _ => false
        };
    }

    private static bool SameMatchBehavior(AutomationAction left, AutomationAction right) => (left, right) switch
    {
        (IVisualKeyWait a, IVisualKeyWait b) => a.WaitForDisappear == b.WaitForDisappear && a.HoldKeys == b.HoldKeys,
        (ClickImageAction a, ClickImageAction b) => a.RightClick == b.RightClick && a.OffsetX == b.OffsetX && a.OffsetY == b.OffsetY,
        (ClickColorAction a, ClickColorAction b) => a.RightClick == b.RightClick && a.OffsetX == b.OffsetX && a.OffsetY == b.OffsetY,
        _ => false
    };
}
