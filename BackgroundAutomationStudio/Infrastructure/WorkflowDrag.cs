using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using BackgroundAutomationStudio.Models;
using BackgroundAutomationStudio.Services;
using BackgroundAutomationStudio.ViewModels;

namespace BackgroundAutomationStudio.Infrastructure;

/// <summary>Only the window that started this drag holds the row or palette type.
/// OLE gets an opaque token, never a project step, its contents or a magic text command.</summary>
internal sealed class WorkflowDrag : IDisposable
{
    private const string Format = "BackgroundAutomationStudio.WorkflowDrag";
    private readonly byte[] _token = Guid.NewGuid().ToByteArray();
    private readonly ObservableCollection<AutomationAction> _rows;
    private readonly AutomationAction? _row;
    private readonly string? _block;
    private bool _active = true;

    internal DataObject Data { get; } = new();
    internal DragDropEffects Effect => _row is null ? DragDropEffects.Copy : DragDropEffects.Move;

    private WorkflowDrag(MainViewModel vm, AutomationAction? row, string? block)
    {
        _rows = vm.Actions;
        _row = row;
        _block = block;
        Data.SetData(Format, new System.IO.MemoryStream(_token, writable: false), autoConvert: false);
        _rows.CollectionChanged += RowsChanged;
    }

    internal static WorkflowDrag? Start(MainViewModel vm, AutomationAction? row, string? block)
    {
        if (!vm.CanEditWorkflow || (row is null ? block is null || ActionCatalog.Find(block) == null :
                block != null || !vm.Actions.Contains(row))) return null;
        return new WorkflowDrag(vm, row, block);
    }

    internal DragDropEffects Accept(MainViewModel vm, IDataObject data, DragDropEffects offered)
    {
        if (!_active || !vm.CanEditWorkflow || !ReferenceEquals(vm.Actions, _rows) || (offered & Effect) == 0 ||
            data.GetData(Format, false) is not System.IO.MemoryStream { Length: 16 } token ||
            !token.ToArray().AsSpan().SequenceEqual(_token))
            return DragDropEffects.None;
        return Effect;
    }

    internal DragDropEffects Drop(MainViewModel vm, IDataObject data, DragDropEffects offered, AutomationAction? target)
    {
        if (Accept(vm, data, offered) == DragDropEffects.None) return DragDropEffects.None;
        Dispose(); // One drop only, even if the action editor opens a nested dispatcher.
        var to = target == null ? _rows.Count : _rows.IndexOf(target);
        if (to < 0) return DragDropEffects.None;
        if (_row != null)
        {
            var from = _rows.IndexOf(_row);
            // A move occupies the destination row's index. Blank space moves to the end.
            to = Math.Min(to, _rows.Count - 1);
            if (from < 0 || from == to) return DragDropEffects.None;
            vm.MoveAction(from, to);
        }
        else
        {
            var count = _rows.Count;
            vm.AddActionAt(_block!, to);
            if (_rows.Count == count) return DragDropEffects.None;
        }
        return Effect;
    }

    private void RowsChanged(object? sender, NotifyCollectionChangedEventArgs e) => Dispose();

    public void Dispose()
    {
        if (!_active) return;
        _active = false;
        _rows.CollectionChanged -= RowsChanged;
    }
}
