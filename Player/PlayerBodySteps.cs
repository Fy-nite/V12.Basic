using System;
using System.Numerics;
using V12.Core.Interfaces.Physics;

namespace V12.Basic.Player;

/// <summary>
/// Planar, gravity-free integration. Use it for samples that only need movement
/// on a floor, or as the fallback when no physics body exists.
/// </summary>
public sealed class KinematicBodyStep : IPlayerBodyStep
{
    public float JumpSpeed { get; set; }

    public void Read(in PlayerContext context, ref PlayerBody body)
    {
        // The body already holds the previous tick's result.
    }

    public void Apply(in PlayerContext context, in PlayerCommand command, ref PlayerBody body)
    {
        Vector3 velocity = command.DesiredVelocity
                           + command.Impulse
                           + command.Force * context.DeltaTime;

        if (command.Jump && JumpSpeed > 0f)
            velocity.Y = JumpSpeed;

        if (command.HasPosition)
            body.Position = command.Position;
        else
            body.Position += command.PositionOffset + velocity * context.DeltaTime;

        // An anchored pose (a seat) is not integrated: keep the body still and
        // let the step report the pose the carrier put it at.
        body.Velocity = command.HasPosition ? Vector3.Zero : velocity;

        if (command.HasOrientation)
        {
            body.Orientation = command.Orientation;
            body.HasOrientation = true;
            body.Yaw = PlayerBodyPose.YawFrom(command.Orientation);
        }

        body.Grounded = true;
    }
}

/// <summary>Pose helpers shared by the body steps.</summary>
internal static class PlayerBodyPose
{
    /// <summary>Yaw of a full orientation using the engine's -Z forward.</summary>
    public static float YawFrom(Quaternion orientation)
    {
        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, orientation);
        return MathF.Atan2(-forward.X, -forward.Z);
    }

    public static Quaternion RotationOf(in PlayerBody body)
        => body.HasOrientation
            ? body.Orientation
            : Quaternion.CreateFromYawPitchRoll(body.Yaw, 0f, 0f);
}

/// <summary>
/// Drives a physics character controller. <see cref="Read"/> pulls the current
/// position, velocity and grounded state out of the backend before the mode runs;
/// <see cref="Apply"/> writes the desired horizontal velocity and lets the
/// controller resolve collision and gravity.
///
/// The physics system owns the element transform for a simulated body, so this
/// step reports <see cref="WritesBodyTransform"/> false.
///
/// For a dynamic (non-character) body use <see cref="PhysicsDynamicBodyStep"/>:
/// overwriting a dynamic body's velocity every tick cancels contacts.
/// </summary>
public sealed class PhysicsCharacterBodyStep : IPlayerBodyStep
{
    private readonly IPhysicsBody _body;

    public PhysicsCharacterBodyStep(IPhysicsBody body)
    {
        _body = body ?? throw new ArgumentNullException(nameof(body));
    }

    public float JumpSpeed { get; set; } = 5f;

    /// <summary>Write the desired horizontal velocity. True for a character controller.</summary>
    public bool UseVelocity { get; set; } = true;

    public bool LockRotation { get; set; } = true;

    public bool WritesBodyTransform => false;

    public void Read(in PlayerContext context, ref PlayerBody body)
    {
        body.Position = _body.Position;
        body.Velocity = _body.LinearVelocity;
        body.Grounded = _body.IsOnFloor;
    }

    public void Apply(in PlayerContext context, in PlayerCommand command, ref PlayerBody body)
    {
        if (command.HasPosition)
        {
            _body.Position = command.Position;
            _body.LinearVelocity = Vector3.Zero;
            _body.AngularVelocity = Vector3.Zero;
            body.Position = command.Position;
        }
        else if (command.PositionOffset != Vector3.Zero)
        {
            _body.Position += command.PositionOffset;
        }

        if (command.HasOrientation)
        {
            _body.Rotation = command.Orientation;
            body.Orientation = command.Orientation;
            body.HasOrientation = true;
            body.Yaw = PlayerBodyPose.YawFrom(command.Orientation);
        }

        if (UseVelocity)
        {
            Vector3 current = _body.LinearVelocity;
            float vertical = current.Y;

            if (command.Jump && _body.IsOnFloor)
                vertical = JumpSpeed;

            _body.LinearVelocity = new Vector3(
                command.DesiredVelocity.X,
                vertical,
                command.DesiredVelocity.Z);

            body.Velocity = _body.LinearVelocity;
        }

        if (command.Force != Vector3.Zero)
            _body.AddForce(command.Force);

        if (command.Impulse != Vector3.Zero)
            _body.AddImpulse(command.Impulse);

        if (LockRotation)
            _body.LockRotation = true;
    }
}

/// <summary>
/// A physical walk on a dynamic rigid body. Instead of overwriting velocity, the
/// step accelerates toward the command with a capped impulse, so contacts,
/// pushes and moving platforms still act on the player. Jump is an upward
/// impulse, and gravity stays the backend's job.
///
/// Grounded state comes from the body's floor probe; set
/// <see cref="V12.Basic.Components.PhysicsBodyComponent.GroundProbeDistance"/> on a
/// dynamic body, because the backend only probes character controllers by
/// default. Without a probe the body never reports grounded and cannot jump.
/// </summary>
public sealed class PhysicsDynamicBodyStep : IPlayerBodyStep
{
    private readonly IPhysicsBody _body;

    public PhysicsDynamicBodyStep(IPhysicsBody body)
    {
        _body = body ?? throw new ArgumentNullException(nameof(body));
    }

    public float JumpSpeed { get; set; } = 5f;

    /// <summary>
    /// Grace after leaving the ground during which a jump still counts. A ground
    /// probe can report false for a frame on a seam or a moving platform, and a
    /// dropped jump reads as a broken button.
    /// </summary>
    public float CoyoteTime { get; set; } = 0.12f;

    /// <summary>How hard the body is pushed toward the desired velocity on the ground.</summary>
    public float GroundAcceleration { get; set; } = 60f;

    /// <summary>Reduced acceleration while airborne, so jumps keep their arc.</summary>
    public float AirAcceleration { get; set; } = 12f;

    public bool LockRotation { get; set; } = true;

    public bool WritesBodyTransform => false;

    private float _sinceGrounded = float.PositiveInfinity;

    public void Read(in PlayerContext context, ref PlayerBody body)
    {
        body.Position = _body.Position;
        body.Velocity = _body.LinearVelocity;
        body.Grounded = _body.IsOnFloor;
        _sinceGrounded = body.Grounded ? 0f : _sinceGrounded + context.DeltaTime;
    }

    public void Apply(in PlayerContext context, in PlayerCommand command, ref PlayerBody body)
    {
        if (command.HasPosition)
        {
            _body.Position = command.Position;
            _body.LinearVelocity = Vector3.Zero;
            _body.AngularVelocity = Vector3.Zero;
            body.Position = command.Position;
            body.Velocity = Vector3.Zero;
        }
        else if (command.PositionOffset != Vector3.Zero)
        {
            _body.Position += command.PositionOffset;
        }

        if (command.HasOrientation)
        {
            _body.Rotation = command.Orientation;
            body.Orientation = command.Orientation;
            body.HasOrientation = true;
            body.Yaw = PlayerBodyPose.YawFrom(command.Orientation);
        }

        float dt = MathF.Max(1e-5f, context.DeltaTime);
        float mass = _body.Mass > 0f ? _body.Mass : 1f;

        Vector3 velocity = _body.LinearVelocity;
        Vector3 horizontal = new(velocity.X, 0f, velocity.Z);
        Vector3 target = new(command.DesiredVelocity.X, 0f, command.DesiredVelocity.Z);

        float acceleration = body.Grounded ? GroundAcceleration : AirAcceleration;
        Vector3 delta = target - horizontal;
        float maxDelta = MathF.Max(0f, acceleration) * dt;
        if (delta.LengthSquared() > maxDelta * maxDelta)
            delta = maxDelta > 0f ? Vector3.Normalize(delta) * maxDelta : Vector3.Zero;

        Vector3 impulse = delta * mass + command.Impulse;

        if (command.Jump && (body.Grounded || _sinceGrounded <= CoyoteTime) && JumpSpeed > 0f)
            impulse += Vector3.UnitY * (JumpSpeed * mass);

        if (impulse != Vector3.Zero)
            _body.AddImpulse(impulse);

        if (command.Force != Vector3.Zero)
            _body.AddForce(command.Force);

        if (LockRotation)
            _body.LockRotation = true;

        body.Velocity = _body.LinearVelocity;
    }
}
