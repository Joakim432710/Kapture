using System.Numerics;

namespace Screenshotter.Editor;

/// <summary>An undoable editor operation.</summary>
public interface IEditorCommand
{
    void Do(ShapeDocument doc);
    void Undo(ShapeDocument doc);
}

/// <summary>
/// The annotation document: an ordered list of shapes (index = z-order), the current selection, and
/// an explicit command/undo stack (granular and cheap — no whole-scene snapshots).
/// </summary>
public sealed class ShapeDocument
{
    private readonly List<Shape> _shapes = new();
    private readonly Stack<IEditorCommand> _undo = new();
    private readonly Stack<IEditorCommand> _redo = new();

    public IReadOnlyList<Shape> Shapes => _shapes;
    public Shape? Selected { get; set; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    public void Execute(IEditorCommand cmd)
    {
        cmd.Do(this);
        _undo.Push(cmd);
        _redo.Clear();
    }

    public void Undo()
    {
        if (_undo.Count == 0) return;
        IEditorCommand c = _undo.Pop();
        c.Undo(this);
        _redo.Push(c);
    }

    public void Redo()
    {
        if (_redo.Count == 0) return;
        IEditorCommand c = _redo.Pop();
        c.Do(this);
        _undo.Push(c);
    }

    public void AddShape(Shape shape) => Execute(new AddShapeCommand(shape));

    public void DeleteSelected()
    {
        if (Selected is not { } s) return;
        int index = _shapes.IndexOf(s);
        if (index >= 0) Execute(new DeleteShapeCommand(s, index));
    }

    /// <summary>Records a completed move/resize (the shape is already in its final state).</summary>
    public void CommitTransform(Shape shape, object before) =>
        Execute(new TransformCommand(shape, before, shape.CaptureState()));

    /// <summary>Topmost shape under the point, or null.</summary>
    public Shape? HitTest(Vector2 p, float tolerance)
    {
        for (int i = _shapes.Count - 1; i >= 0; i--)
            if (_shapes[i].HitTest(p, tolerance)) return _shapes[i];
        return null;
    }

    internal void AddInternal(Shape s) => _shapes.Add(s);
    internal void InsertInternal(int index, Shape s) => _shapes.Insert(Math.Clamp(index, 0, _shapes.Count), s);
    internal void RemoveInternal(Shape s) => _shapes.Remove(s);
}

public sealed class AddShapeCommand(Shape shape) : IEditorCommand
{
    public void Do(ShapeDocument doc) { doc.AddInternal(shape); doc.Selected = shape; }
    public void Undo(ShapeDocument doc) { doc.RemoveInternal(shape); if (doc.Selected == shape) doc.Selected = null; }
}

public sealed class DeleteShapeCommand(Shape shape, int index) : IEditorCommand
{
    public void Do(ShapeDocument doc) { doc.RemoveInternal(shape); if (doc.Selected == shape) doc.Selected = null; }
    public void Undo(ShapeDocument doc) { doc.InsertInternal(index, shape); doc.Selected = shape; }
}

public sealed class TransformCommand(Shape shape, object before, object after) : IEditorCommand
{
    public void Do(ShapeDocument doc) => shape.RestoreState(after);
    public void Undo(ShapeDocument doc) => shape.RestoreState(before);
}
