namespace HkEngine.Core;

public sealed class UndoHistory
{
    private readonly Stack<string> _undoStack = new();
    private readonly Stack<string> _redoStack = new();
    private readonly int _maxDepth;

    public UndoHistory(int maxDepth = 50)
    {
        _maxDepth = Math.Max(5, maxDepth);
    }

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;

    public void Record(string snapshotJson)
    {
        if (_undoStack.Count > 0 && string.Equals(_undoStack.Peek(), snapshotJson, StringComparison.Ordinal))
            return;

        _undoStack.Push(snapshotJson);
        if (_undoStack.Count > _maxDepth)
        {
            var kept = _undoStack.Take(_maxDepth).Reverse().ToList();
            _undoStack.Clear();
            foreach (var item in kept) _undoStack.Push(item);
        }
        _redoStack.Clear();
    }

    public string? Undo(string currentSnapshotJson)
    {
        if (_undoStack.Count == 0) return null;
        _redoStack.Push(currentSnapshotJson);
        return _undoStack.Pop();
    }

    public string? Redo(string currentSnapshotJson)
    {
        if (_redoStack.Count == 0) return null;
        _undoStack.Push(currentSnapshotJson);
        return _redoStack.Pop();
    }

    public void Clear()
    {
        _undoStack.Clear();
        _redoStack.Clear();
    }
}
