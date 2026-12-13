using System.Numerics;
using V12.Core;
using V12.Core.Interfaces.Physics;

namespace V12.Basic.Player;

/// <summary>
/// The local "up" of a player from the sampled gravity field: opposite the
/// acceleration, so on a spherical planet it points away from the centre.
///
/// The player stack is world-up by default (<see cref="WalkMotionMode"/> builds
/// its basis in the XZ plane, and both physics steps treat world Y as vertical).
/// A motion mode or body step that needs to stand on a sphere asks here instead
/// of assuming <see cref="Vector3.UnitY"/>.
/// </summary>
public static class GravityUp
{
    /// <summary>
    /// Up at <paramref name="position"/>, from the rig owner's backend. The
    /// uniform field and any point-mass field are summed the same way the
    /// backend integrates them, so this agrees with what actually pulls the body.
    /// Zero gravity reports world up, which keeps planar scenes usable.
    /// </summary>
    public static Vector3 At(in PlayerContext context, Vector3 position)
        => At(context.Root, position);

    /// <summary>Up at a world position from a game root's physics backend.</summary>
    public static Vector3 At(GameRoot? root, Vector3 position)
        => TrySampleGravity(root, position, out var gravity)
            ? Vector3.Normalize(-gravity)
            : Vector3.UnitY;

    /// <summary>
    /// The acceleration this backend would apply at <paramref name="position"/>:
    /// its uniform gravity plus, when it supports one, the point-mass field.
    /// False when the result is unusable (no backend, or zero gravity).
    /// </summary>
    public static bool TrySampleGravity(GameRoot? root, Vector3 position, out Vector3 gravity)
    {
        gravity = Vector3.Zero;
        if (root?.PhysicsBackend is not { } backend)
            return false;

        gravity = backend.Gravity;
        if (backend is IGravityFieldBackend { GravityField: { } field })
            gravity += field.SampleAcceleration(position);

        return gravity.LengthSquared() > 1e-8f;
    }

    /// <summary>
    /// A forward vector on the tangent plane for a yaw, treating the engine's
    /// -Z convention as north. The result is perpendicular to
    /// <paramref name="up"/> and normalised; world up reproduces the planar
    /// walk's <c>(-sin, 0, -cos)</c>.
    /// </summary>
    public static Vector3 ForwardFromYaw(float yaw, Vector3 up)
    {
        var world = new Vector3(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
        var forward = world - up * Vector3.Dot(world, up);
        return forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : BaseForward(up);
    }

    /// <summary>Right-hand side of the tangent frame for an up vector.</summary>
    public static Vector3 Right(Vector3 forward, Vector3 up)
    {
        var right = Vector3.Cross(forward, up);
        return right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : BaseRight(up);
    }

    /// <summary>
    /// Rotation whose local Y is <paramref name="up"/>, local -Z is
    /// <paramref name="forward"/> and local X is <paramref name="right"/>. This
    /// is the orientation a body needs to stand on a sphere; the engine's
    /// forward is -Z, so the third basis row is -forward.
    /// </summary>
    public static Quaternion RotationFromBasis(Vector3 right, Vector3 up, Vector3 forward)
    {
        var matrix = new Matrix4x4(
            right.X, right.Y, right.Z, 0f,
            up.X, up.Y, up.Z, 0f,
            -forward.X, -forward.Y, -forward.Z, 0f,
            0f, 0f, 0f, 1f);

        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(matrix));
    }

    /// <summary>A forward on the tangent plane with no carried heading.</summary>
    public static Vector3 BaseForward(Vector3 up)
    {
        var right = BaseRight(up);
        var forward = Vector3.Cross(up, right);
        return forward.LengthSquared() > 1e-6f ? Vector3.Normalize(forward) : -Vector3.UnitZ;
    }

    /// <summary>A right on the tangent plane with no carried heading.</summary>
    public static Vector3 BaseRight(Vector3 up)
    {
        // Pick a reference that is not parallel to up, so the cross product is
        // stable at the poles instead of collapsing to zero.
        var reference = MathF.Abs(Vector3.Dot(up, Vector3.UnitZ)) < 0.9f
            ? Vector3.UnitZ
            : Vector3.UnitX;

        var right = Vector3.Cross(up, reference);
        return right.LengthSquared() > 1e-6f ? Vector3.Normalize(right) : Vector3.UnitX;
    }
}
