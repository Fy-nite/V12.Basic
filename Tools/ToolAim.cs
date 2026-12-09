using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;

namespace V12.Basic.Tools;

/// <summary>
/// Shared aiming helpers for the laser, tools and grabbers. Desktop aims from
/// the desktop camera, XR aims from the tracked hand, and both use the same
/// player-body skip so the ray does not stop on the capsule it starts inside.
/// </summary>
internal static class ToolAim
{
    public static (Vector3 origin, Vector3 direction, Quaternion rotation) PoseOf(Matrix4x4 matrix)
    {
        var origin = new Vector3(matrix.M41, matrix.M42, matrix.M43);

        var right = new Vector3(matrix.M11, matrix.M12, matrix.M13);
        var up = new Vector3(matrix.M21, matrix.M22, matrix.M23);
        var back = new Vector3(matrix.M31, matrix.M32, matrix.M33);

        if (right.LengthSquared() > 1e-8f) right = Vector3.Normalize(right); else right = Vector3.UnitX;
        if (up.LengthSquared() > 1e-8f) up = Vector3.Normalize(up); else up = Vector3.UnitY;
        if (back.LengthSquared() > 1e-8f) back = Vector3.Normalize(back); else back = Vector3.UnitZ;

        var forward = -back;
        var correctedRight = Vector3.Normalize(Vector3.Cross(up, back));
        var correctedUp = Vector3.Cross(back, correctedRight);

        var basis = new Matrix4x4(
            correctedRight.X, correctedRight.Y, correctedRight.Z, 0f,
            correctedUp.X, correctedUp.Y, correctedUp.Z, 0f,
            back.X, back.Y, back.Z, 0f,
            0f, 0f, 0f, 1f);

        var rotation = Quaternion.CreateFromRotationMatrix(basis);
        return (origin, Vector3.Normalize(forward), rotation);
    }

    public static IWorldElement? FindCamera(IWorldElement owner)
    {
        var root = owner.GetRoot();
        var named = root.FindChildByNameRecursive("DesktopCamera")
            ?? root.FindChildByNameRecursive("PlayerCamera3D");
        if (named != null && named.GetComponent<CameraComponent>() != null)
            return named;

        foreach (var child in Descendants(root))
            if (child.GetComponent<CameraComponent>() != null)
                return child;

        return null;
    }

    public static void FindHands(
        IWorldElement owner,
        out IWorldElement? left,
        out IWorldElement? right)
    {
        left = null;
        right = null;

        foreach (var child in Descendants(owner.GetRoot()))
        {
            if (child.GetComponent<XRHandComponent>() is not { } hand)
                continue;

            if (hand.Side == HandSide.Left) left ??= child;
            else right ??= child;
        }
    }

    public static IWorldElement? FindElementForBody(GameRoot? root, IPhysicsBody body)
    {
        return root?.FindElement(element =>
        {
            var component = element.GetComponent<PhysicsBodyComponent>();
            return component?.Body != null && ReferenceEquals(component.Body, body);
        });
    }

    private static IEnumerable<IWorldElement> Descendants(IWorldElement root)
    {
        foreach (var child in root.Children)
        {
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }
}
