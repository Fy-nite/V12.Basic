using System;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Commands;

/// <summary>
/// Deep-copies the selected element under the same parent (or the world root)
/// and removes the copy on undo. The copy keeps its own fresh ids and uids, and
/// redo re-adds the exact same copy.
/// </summary>
public sealed class DuplicateCommand : IWorldCommand
{
    private readonly IWorldElement _source;
    private readonly IWorldElement? _parent;
    private readonly IWorldElement _duplicate;

    private DuplicateCommand(
        IWorldElement source,
        IWorldElement? parent,
        IWorldElement duplicate)
    {
        _source = source;
        _parent = parent;
        _duplicate = duplicate;
    }

    public string Description => "Duplicate";

    public IWorldElement Source => _source;
    public IWorldElement? Parent => _parent;
    public IWorldElement Duplicate => _duplicate;

    public static DuplicateCommand? TryCreate(
        IWorldElement source,
        IWorldElement? parent = null)
    {
        if (source == null)
            return null;

        var duplicate = ElementClone.Clone(source);
        return duplicate == null
            ? null
            : new DuplicateCommand(source, parent ?? source.Parent, duplicate);
    }

    public void Apply(World world)
    {
        if (_parent != null)
            _parent.AddChild(_duplicate);
        else
            world.AddElement(_duplicate);
    }

    public void Undo(World world)
    {
        if (_duplicate.Parent != null)
            _duplicate.Parent.RemoveChild(_duplicate);
        else
            world.RemoveElement(_duplicate);
    }
}
