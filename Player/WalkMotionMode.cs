using System;
using System.Numerics;

namespace V12.Basic.Player;

/// <summary>
/// Planar walking with acceleration, friction, air control and jump. The mode
/// only shapes a desired velocity; <see cref="KinematicBodyStep"/> integrates it
/// and <see cref="PhysicsCharacterBodyStep"/> turns it into a character
/// controller velocity. That is the "physical walk": same mode, different body
/// step.
/// </summary>
public sealed class WalkMotionMode : IPlayerMotionMode
{
    public string Name => "walk";

    public float MoveSpeed { get; set; } = 3.2f;
    public float SprintMultiplier { get; set; } = 1.8f;

    /// <summary>Radians per second per unit of look intent.</summary>
    public float LookSpeed { get; set; } = 1.6f;

    public float GroundAcceleration { get; set; } = 40f;
    public float AirAcceleration { get; set; } = 8f;
    public float GroundFriction { get; set; } = 12f;
    public float AirFriction { get; set; } = 0.5f;

    public void Enter(in PlayerContext context, ref PlayerBody body)
    {
        body.Velocity = Vector3.Zero;
        body.Grounded = true;
    }

    public void Exit(in PlayerContext context, ref PlayerBody body)
    {
        body.Velocity = Vector3.Zero;
    }

    public void Tick(
        in PlayerContext context,
        in PlayerIntent intent,
        ref PlayerBody body,
        ref PlayerCommand command)
    {
        if (intent.Look.X != 0f || intent.LookDelta.X != 0f)
            body.Yaw -= intent.Look.X * LookSpeed * context.DeltaTime + intent.LookDelta.X;

        // Engine convention: an unrotated element faces -Z. Yaw turns that
        // vector, so forward is (-sin, 0, -cos) and right is its cross with up.
        // In XR the basis is the head yaw, so a stick push goes where the player
        // looks even when the rig itself has not turned.
        float basisYaw = body.HasMovementYaw ? body.MovementYaw : body.Yaw;
        Vector3 forward = new(-MathF.Sin(basisYaw), 0f, -MathF.Cos(basisYaw));
        Vector3 right = new(-forward.Z, 0f, forward.X);

        Vector3 move = right * intent.Move.X + forward * intent.Move.Y;
        if (move.LengthSquared() > 1f)
            move = Vector3.Normalize(move);

        float speed = MoveSpeed * (intent.Sprint ? SprintMultiplier : 1f);
        Vector3 target = move * speed;

        // Carrier motion (a platform, a vehicle deck) is not the player's own
        // velocity. Shape only the velocity relative to the carrier, then add it
        // back; otherwise standing still on a mover feeds its speed into the
        // walk target and the two compound until the player is launched.
        Vector3 carrier = new(body.CarrierVelocity.X, 0f, body.CarrierVelocity.Z);
        Vector3 current = new(body.Velocity.X - carrier.X, 0f, body.Velocity.Z - carrier.Z);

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

        command.DesiredVelocity = new Vector3(current.X + carrier.X, 0f, current.Z + carrier.Z);
        command.Jump = intent.Jump;
    }
}
