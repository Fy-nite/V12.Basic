using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Commands;

/// <summary>Restores an element's local transform.</summary>
public sealed class TransformCommand : IWorldCommand
{
    private readonly IWorldElement _element;
    private readonly TRS _before;
    private readonly TRS _after;

    public TransformCommand(IWorldElement element, TRS before, TRS after)
    {
        _element = element;
        _before = before;
        _after = after;
    }

    public string Description => "Transform";

    public IWorldElement Element => _element;
    public TRS Before => _before;
    public TRS After => _after;

    public void Apply(World world) => _element.LocalTransform = _after;

    public void Undo(World world) => _element.LocalTransform = _before;
}
