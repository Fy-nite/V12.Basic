using System;
using System.Numerics;
using V12.Core.Interfaces.Physics;

namespace V12.Basic.Player;

/// <summary>
/// <see cref="PhysicsCharacterBodyStep"/> and <see cref="PhysicsDynamicBodyStep"/>
/// for a body whose vertical is its own up vector instead of world Y. Use it with
/// <see cref="SphericalWalkMotionMode"/> so a player on a planet jumps away from
/// the surface and keeps the radial velocity the backend integrated.
///
/// Both planar steps assume world Y in three places, which is exactly what makes
/// them wrong on a sphere:
/// <list type="bullet">
/// <item>the "vertical" they preserve or jump along is the Y component;</item>
/// <item>the horizontal they shape is the XZ plane, so radial motion looks like
/// horizontal speed and gets cancelled every tick;</item>
/// <item>a jump is a <see cref="Vector3.UnitY"/> impulse, which on the equator
/// pushes the player sideways instead of up.</item>
/// </list>
/// This step replaces each with a projection onto, and a direction along, the up
/// vector sampled from the gravity field at the body.
/// </summary>
public sealed class GravityAlignedBodyStep : IPlayerBodyStep
{
    private readonly IPhysicsBody _body;
    private readonly bool _character;

    /// <param name="body">Backend body the rig drives.</param>
    /// <param name="character">
    /// True for a character controller (the step writes an absolute velocity),
    /// false for a dynamic body (the step adds a capped impulse so contacts and
    /// carried platforms still act on the player).
    /// </param>
    public GravityAlignedBodyStep(IPhysicsBody body, bool character)
    {
        _body = body ?? throw new ArgumentNullException(nameof(body));
        _character = character;
    }

    public float JumpSpeed { get; set; } = 5f;

    /// <summary>Grace after leaving the ground during which a jump still counts.</summary>
    public float CoyoteTime { get; set; } = 0.12f;

    /// <summary>How hard the body is pushed toward the desired velocity on the ground.</summary>
    public float GroundAcceleration { get; set; } = 60f;

    /// <summary>Reduced acceleration while airborne, so jumps keep their arc.</summary>
    public float AirAcceleration { get; set; } = 12f;

    public bool LockRotation { get; set; } = true;

    /// <summary>The physics system owns the element transform for a simulated body.</summary>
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

        // Sample up where the body will move, not at the spawn or the body step's
        // first read; the two differ by a whole tick once the player is moving.
        var up = GravityUp.At(context, _body.Position);

        var velocity = _body.LinearVelocity;
        float radialSpeed = Vector3.Dot(velocity, up);
        var tangent = velocity - up * radialSpeed;

        var desired = command.DesiredVelocity;
        desired -= up * Vector3.Dot(desired, up);

        bool wantsJump = command.Jump
                         && JumpSpeed > 0f
                         && (body.Grounded || _sinceGrounded <= CoyoteTime);

        if (_character)
        {
            // A character controller takes an absolute velocity. Preserve the
            // radial component the backend resolved (gravity, a slope, a jump in
            // flight) and drive only the tangent.
            if (wantsJump)
                radialSpeed = JumpSpeed;

            _body.LinearVelocity = desired + up * radialSpeed;
        }
        else
        {
            float dt = MathF.Max(1e-5f, context.DeltaTime);
            float mass = _body.Mass > 0f ? _body.Mass : 1f;
            float acceleration = body.Grounded ? GroundAcceleration : AirAcceleration;

            var delta = desired - tangent;
            float maxDelta = MathF.Max(0f, acceleration) * dt;
            if (delta.LengthSquared() > maxDelta * maxDelta)
                delta = maxDelta > 0f ? Vector3.Normalize(delta) * maxDelta : Vector3.Zero;

            var impulse = delta * mass;
            if (wantsJump)
                impulse += up * (JumpSpeed * mass);

            if (impulse != Vector3.Zero)
                _body.AddImpulse(impulse);
        }

        if (command.Force != Vector3.Zero)
            _body.AddForce(command.Force);

        if (command.Impulse != Vector3.Zero)
            _body.AddImpulse(command.Impulse);

        if (LockRotation)
            _body.LockRotation = true;

        body.Velocity = _body.LinearVelocity;
    }
}
