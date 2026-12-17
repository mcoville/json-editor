namespace JsonEditor.Core;

/// <summary>A reversible document edit.</summary>
public interface IEditAction
{
    void Undo();
    void Redo();
}

/// <summary>
/// An edit that can absorb a newer edit of the same target (e.g. consecutive
/// keystrokes in one field collapse into a single undo entry).
/// </summary>
public interface IMergeableEditAction : IEditAction
{
    string MergeKey { get; }
    void MergeFrom(IEditAction newer);
}

/// <summary>Bounded undo/redo stack with support for merging consecutive edits.</summary>
public sealed class UndoRedoManager
{
    private const int Limit = 200;
    private readonly List<IEditAction> _undo = [];
    private readonly List<IEditAction> _redo = [];

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public void Push(IEditAction action)
    {
        _redo.Clear();
        if (_undo.Count > 0
            && _undo[^1] is IMergeableEditAction mergeable
            && action is IMergeableEditAction newer
            && mergeable.MergeKey == newer.MergeKey)
        {
            mergeable.MergeFrom(newer); // collapse into the existing entry
            return;
        }
        _undo.Add(action);
        if (_undo.Count > Limit) _undo.RemoveAt(0);
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        var action = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        action.Undo();
        _redo.Add(action);
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        var action = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        action.Redo();
        _undo.Add(action);
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
    }
}