using System.Numerics;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Player;

/// <summary>
/// Converts between an element's parent-local pose, which is what
/// <c>LocalTransform</c> stores, and the world pose the physics backend
/// simulates in.
///
/// A player tree can sit anywhere: at the world root, under a planet group, or
/// inside a moving platform. The backend has no hierarchy, so every body is
/// created and read in world space; the element is the thing that is local.
/// These helpers are the one place that conversion happens, so the physics
/// system and the rig cannot disagree about it.
/// </summary>
internal static class ElementSpace
{
    /// <summary>World-space position of an element's origin.</summary>
    public static Vector3 WorldPosition(IWorldElement element)
    {
        Matrix4x4 world = element.WorldTransform;
        return new Vector3(world.M41, world.M42, world.M43);
    }

    /// <summary>
    /// Converts a world pose back into the element's parent-local pose. A root
    /// element (or an identity parent) is a straight copy, which is the common
    /// case and costs nothing.
    /// </summary>
    public static bool TryWorldToLocal(IWorldElement element, Vector3 worldPosition,
        Quaternion worldRotation, out Vector3 localPosition, out Quaternion localRotation)
    {
        localPosition = worldPosition;
        localRotation = worldRotation;

        if (element.Parent is not { } parent)
            return true;

        var world = Matrix4x4.CreateFromQuaternion(worldRotation)
                    * Matrix4x4.CreateTranslation(worldPosition);

        if (!Matrix4x4.Invert(parent.WorldTransform, out var inverseParent))
            return false;

        if (!Matrix4x4.Decompose(world * inverseParent, out _, out localRotation, out localPosition))
            return false;

        return true;
    }

    /// <summary>Converts an element's local pose into world space.</summary>
    public static bool TryLocalToWorld(IWorldElement element, Vector3 localPosition,
        Quaternion localRotation, out Vector3 worldPosition, out Quaternion worldRotation)
    {
        worldPosition = localPosition;
        worldRotation = localRotation;

        if (element.Parent is not { } parent)
            return true;

        var local = Matrix4x4.CreateScale(element.LocalTransform.Scale)
                    * Matrix4x4.CreateFromQuaternion(localRotation)
                    * Matrix4x4.CreateTranslation(localPosition);

        if (!Matrix4x4.Decompose(local * parent.WorldTransform,
                out _, out worldRotation, out worldPosition))
            return false;

        return true;
    }

    /// <summary>
    /// True when every ancestor's world transform can be inverted, which is what
    /// makes a nested simulated body well-defined. A sheared or mirrored group
    /// cannot be expressed as a local pose, so a player under one is refused
    /// rather than silently drifting.
    /// </summary>
    public static bool HasInvertibleAncestry(IWorldElement? element)
    {
        for (var current = element?.Parent; current is not null; current = current.Parent)
        {
            if (!Matrix4x4.Invert(current.WorldTransform, out _))
                return false;
        }

        return true;
    }
}
