using System.Numerics;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Commands;

/// <summary>
/// Moves an element under a new parent (or the world root) and restores the
/// old parent and local pose on undo. The world pose is preserved by default,
/// so reparenting does not visually jump the element.
/// </summary>
public sealed class ReparentCommand : IWorldCommand
{
    private readonly IWorldElement _element;
    private readonly IWorldElement? _oldParent;
    private readonly IWorldElement? _newParent;
    private readonly TRS _oldLocal;
    private readonly TRS _newLocal;

    public ReparentCommand(IWorldElement element, IWorldElement? newParent)
    {
        _element = element;
        _oldParent = element.Parent;
        _oldLocal = element.LocalTransform;
        _newParent = newParent;
        _newLocal = LocalUnder(element, newParent);
    }

    public string Description => "Reparent";

    public IWorldElement Element => _element;
    public IWorldElement? OldParent => _oldParent;
    public IWorldElement? NewParent => _newParent;
    public TRS Before => _oldLocal;
    public TRS After => _newLocal;

    public void Apply(World world) => Move(world, _newParent, _newLocal);

    public void Undo(World world) => Move(world, _oldParent, _oldLocal);

    private void Move(World world, IWorldElement? parent, TRS local)
    {
        if (parent != null)
        {
            parent.AddChild(_element);
        }
        else
        {
            if (_element.Parent != null)
                _element.Parent.RemoveChild(_element);
            else
                world.RemoveElement(_element);

            world.AddElement(_element);
        }

        _element.LocalTransform = local;
    }

    private static TRS LocalUnder(IWorldElement element, IWorldElement? parent)
    {
        var worldPose = element.WorldTransform;

        if (parent == null)
        {
            return Matrix4x4.Decompose(
                worldPose,
                out Vector3 scale,
                out Quaternion rotation,
                out Vector3 translation)
                ? new TRS(translation, rotation, scale)
                : element.LocalTransform;
        }

        if (!Matrix4x4.Invert(parent.WorldTransform, out var inverse))
            return element.LocalTransform;

        var local = worldPose * inverse;
        return Matrix4x4.Decompose(
            local,
            out Vector3 localScale,
            out Quaternion localRotation,
            out Vector3 localTranslation)
            ? new TRS(localTranslation, localRotation, localScale)
            : element.LocalTransform;
    }
}
