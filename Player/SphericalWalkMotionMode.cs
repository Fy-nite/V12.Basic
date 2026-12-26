using System;
using System.Numerics;

namespace V12.Basic.Player;

/// <summary>
/// <see cref="WalkMotionMode"/> for a body standing on something round: the
/// local gravity direction is up instead of world Y, so the player walks
/// around a planet and the camera keeps its horizon level with the ground.
///
/// The mode only shapes intent. It writes <see cref="PlayerBody.Orientation"/>
/// every tick, which is how the view rig learns to tilt with the surface (a
/// seated player uses the same field for the carrier's full rotation). Pair it
/// with <see cref="GravityAlignedBodyStep"/> so jump and the velocity the
/// step writes are also radial; <see cref="PlayerRigComponent.GravityAligned"/>
/// selects both.
///
/// The carried forward vector is turned around the current up and re-projected
/// onto the new tangent plane each tick. Deriving the heading from a fixed
/// world axis instead snaps 90 degrees when the player walks over a pole.
/// </summary>
public sealed class SphericalWalkMotionMode : IPlayerMotionMode
{
    private Vector3 _forward = -Vector3.UnitZ;
    private bool _hasForward;
    private Vector3 _up = Vector3.UnitY;

    public string Name => "spherical-walk";

    public float MoveSpeed { get; set; } = 3.2f;
    public float SprintMultiplier { get; set; } = 1.8f;

    /// <summary>Radians per second per unit of look intent.</summary>
    public float LookSpeed { get; set; } = 1.6f;

    public float GroundAcceleration { get; set; } = 40f;
    public float AirAcceleration { get; set; } = 8f;
    public float GroundFriction { get; set; } = 12f;
    public float AirFriction { get; set; } = 0.5f;

    /// <summary>The up direction used for the last tick.</summary>
    public Vector3 Up => _up;

    /// <summary>The heading used for the last tick, tangent to the surface.</summary>
    public Vector3 Forward => _forward;

    public void Enter(in PlayerContext context, ref PlayerBody body)
    {
        _up = GravityUp.At(context, body.Position);
        _forward = GravityUp.ForwardFromYaw(body.Yaw, _up);
        _hasForward = true;

        // The mode owns the full orientation from the first tick; leaving a
        // stale seated orientation set would make the view roll on entry.
        body.HasOrientation = false;
    }

    public void Exit(in PlayerContext context, ref PlayerBody body)
    {
        _hasForward = false;

        // A planar mode that follows must go back to yaw-only, or the camera
        // keeps the planet's tilt after the player leaves the surface.
        body.HasOrientation = false;
    }

    public void Tick(
        in PlayerContext context,
        in PlayerIntent intent,
        ref PlayerBody body,
        ref PlayerCommand command)
    {
        var up = GravityUp.At(context, body.Position);
        _up = up;

        // Look turns the heading around the local up, exactly like the planar
        // walk turns its yaw; the rig applies pitch separately.
        float yawDelta = -intent.Look.X * LookSpeed * context.DeltaTime - intent.LookDelta.X;

        if (!_hasForward)
        {
            _forward = GravityUp.ForwardFromYaw(body.Yaw, up);
            _hasForward = true;
        }
        else if (MathF.Abs(yawDelta) > 1e-6f)
        {
            _forward = Vector3.Transform(
                _forward, Quaternion.CreateFromAxisAngle(up, yawDelta));
        }

        var forward = _forward - up * Vector3.Dot(_forward, up);
        forward = forward.LengthSquared() > 1e-6f
            ? Vector3.Normalize(forward)
            : GravityUp.BaseForward(up);
        _forward = forward;

        var right = GravityUp.Right(forward, up);

        // XR sets a movement yaw from the headset. It is only the stick's
        // movement basis: project that world direction onto the surface for
        // the input vector, never into the body heading. Overwriting _forward
        // made the body chase the head around the XR origin every frame, so
        // looking sideways accelerated the view in that direction.
        Vector3 moveForward = forward;
        if (body.HasMovementYaw)
        {
            moveForward = GravityUp.ForwardFromYaw(body.MovementYaw, up);
            moveForward -= up * Vector3.Dot(moveForward, up);
            moveForward = moveForward.LengthSquared() > 1e-6f
                ? Vector3.Normalize(moveForward)
                : forward;
        }
        var moveRight = GravityUp.Right(moveForward, up);

        var move = moveRight * intent.Move.X + moveForward * intent.Move.Y;
        if (move.LengthSquared() > 1f)
            move = Vector3.Normalize(move);

        float speed = MoveSpeed * (intent.Sprint ? SprintMultiplier : 1f);
        var target = move * speed;

        // Carrier motion (a platform, a vehicle deck) is not the player's own
        // velocity. Shape only the velocity relative to the carrier, then add it
        // back, so a mover does not feed its speed into the walk target.
        var carrier = body.CarrierVelocity;
        carrier -= up * Vector3.Dot(carrier, up);

        var velocity = body.Velocity;
        var current = velocity - up * Vector3.Dot(velocity, up) - carrier;

        bool hasInput = intent.Move.LengthSquared() > 0.0001f;
        if (hasInput)
        {
            float acceleration = body.Grounded ? GroundAcceleration : AirAcceleration;
            float blend = 1f - MathF.Exp(-MathF.Max(0f, acceleration) * context.DeltaTime);
            current = Vector3.Lerp(current, target, blend);
        }
        else
        {
            float friction = body.Grounded ? GroundFriction : AirFriction;
            current *= MathF.Exp(-MathF.Max(0f, friction) * context.DeltaTime);
        }

        // Already tangent: the body step only has to keep the radial component
        // the backend integrated, which is what makes the walk follow curvature.
        command.DesiredVelocity = current + carrier;
        command.Jump = intent.Jump;

        body.Yaw = MathF.Atan2(-forward.X, -forward.Z);
        body.Orientation = GravityUp.RotationFromBasis(right, up, forward);
        body.HasOrientation = true;
    }
}
