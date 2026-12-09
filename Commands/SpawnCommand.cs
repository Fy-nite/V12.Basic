using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Commands;

/// <summary>Adds a new element to the world and removes it on undo.</summary>
public sealed class SpawnCommand : IWorldCommand
{
    private readonly IWorldElement _element;
    private readonly IWorldElement? _parent;

    public SpawnCommand(IWorldElement element, IWorldElement? parent = null)
    {
        _element = element;
        _parent = parent;
    }

    public string Description => "Spawn";

    public IWorldElement Element => _element;
    public IWorldElement? Parent => _parent;

    public void Apply(World world)
    {
        if (_parent == null)
            world.AddElement(_element);
        else
            _parent.AddChild(_element);
    }

    public void Undo(World world)
    {
        if (_parent == null)
            world.RemoveElement(_element);
        else
            _parent.RemoveChild(_element);
    }
}
