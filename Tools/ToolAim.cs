using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;

namespace V12.Basic.Tools;

/// <summary>
/// Where a player is aiming: the element that produced the ray (a camera or a
/// tracked hand), its world origin and forward, and the matching rotation.
/// </summary>
public readonly record struct AimPose(
    IWorldElement? Source,
    Vector3 Origin,
    Vector3 Direction,
    Quaternion Rotation);

/// <summary>
/// Shared aiming helpers for the laser, tools, grabbers, buttons and pickups.
/// Desktop aims from the desktop camera, XR aims from the tracked hand, and both
/// use the same player-body skip so the ray does not stop on the capsule it
/// starts inside.
///
/// Search order is the player subtree first, then the scene root. A tree can
/// contain more than one player element (a local tree plus replicated avatars)
/// and a spectator camera elsewhere, so searching the whole root first can pick
/// the wrong one.
/// </summary>
public static class ToolAim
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

    /// <summary>
    /// The aim ray for a player element: the tracked hand in XR, the camera
    /// otherwise, and the player's own forward as a last resort so a headless or
    /// camera-less rig still returns a usable unit direction.
    /// </summary>
    public static AimPose PlayerAim(IWorldElement player, bool xr)
    {
        // The view rig knows which camera and hands it manages, and the tree
        // means they are its children. Ask it first so a game and the engine
        // cannot disagree about where the player is pointing.
        if (player.GetComponent<PlayerViewRigComponent>() is { } view
            && view.TryGetAimRay(out _, out _, out var viewSource)
            && viewSource is not null)
        {
            var (vOrigin, vDirection, vRotation) = PoseOf(viewSource.WorldTransform);
            return new AimPose(viewSource, vOrigin, vDirection, vRotation);
        }

        if (xr)
        {
            FindHands(player, out var left, out var right);
            if ((right ?? left) is { } hand)
            {
                var (origin, direction, rotation) = PoseOf(hand.WorldTransform);
                return new AimPose(hand, origin, direction, rotation);
            }
        }

        if (FindCamera(player) is { } camera)
        {
            var (origin, direction, rotation) = PoseOf(camera.WorldTransform);
            return new AimPose(camera, origin, direction, rotation);
        }

        var (fallbackOrigin, fallbackDirection, fallbackRotation) = PoseOf(player.WorldTransform);
        return new AimPose(player, fallbackOrigin, fallbackDirection, fallbackRotation);
    }

    /// <summary>
    /// Camera below an element, then anywhere in its scene. Prefer this over
    /// walking the root yourself: a player tree keeps its camera as a child.
    /// </summary>
    public static IWorldElement? FindCamera(IWorldElement owner)
    {
        if (FindCameraIn(owner) is { } local)
            return local;

        var root = owner.GetRoot();
        return ReferenceEquals(root, owner) ? null : FindCameraIn(root);
    }

    private static IWorldElement? FindCameraIn(IWorldElement element)
    {
        var named = element.FindChildByNameRecursive("DesktopCamera")
            ?? element.FindChildByNameRecursive("PlayerCamera3D");
        if (named != null && named.GetComponent<CameraComponent>() != null)
            return named;

        foreach (var child in Descendants(element))
            if (child.GetComponent<CameraComponent>() != null)
                return child;

        return null;
    }

    /// <summary>
    /// Tracked hands below the player element, then anywhere in its scene. XR
    /// hands hang off the XR origin child of a player tree.
    /// </summary>
    public static void FindHands(
        IWorldElement owner,
        out IWorldElement? left,
        out IWorldElement? right)
    {
        (left, right) = HandsIn(owner);

        if (left == null && right == null)
        {
            var root = owner.GetRoot();
            if (!ReferenceEquals(root, owner))
                (left, right) = HandsIn(root);
        }
    }

    private static (IWorldElement? Left, IWorldElement? Right) HandsIn(IWorldElement scope)
    {
        IWorldElement? left = null;
        IWorldElement? right = null;

        foreach (var child in Descendants(scope))
        {
            if (child.GetComponent<XRHandComponent>() is not { } hand)
                continue;

            if (hand.Side == HandSide.Left) left ??= child;
            else right ??= child;
        }

        return (left, right);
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
