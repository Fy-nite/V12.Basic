using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Commands;

/// <summary>Removes an element from the world and restores it on undo.</summary>
public sealed class DeleteCommand : IWorldCommand
{
    private readonly IWorldElement _element;
    private readonly IWorldElement? _parent;
    private readonly TRS _transform;

    public DeleteCommand(IWorldElement element)
    {
        _element = element;
        _parent = element.Parent;
        _transform = element.LocalTransform;
    }

    public string Description => "Delete";

    public IWorldElement Element => _element;
    public IWorldElement? Parent => _parent;

    public void Apply(World world)
    {
        if (_parent == null)
            world.RemoveElement(_element);
        else
            _parent.RemoveChild(_element);
    }

    public void Undo(World world)
    {
        _element.LocalTransform = _transform;

        if (_parent == null)
            world.AddElement(_element);
        else
            _parent.AddChild(_element);
    }
}
