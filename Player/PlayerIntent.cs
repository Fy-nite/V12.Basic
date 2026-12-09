using System.Numerics;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Player;

/// <summary>
/// What the player wants this frame. Produced by an <see cref="IPlayerInputSource"/>
/// and consumed by a <see cref="IPlayerMotionMode"/>. This is intent only; it
/// never carries a transform or a velocity.
/// </summary>
public struct PlayerIntent
{
    /// <summary>X is strafe, Y is forward.</summary>
    public Vector2 Move;

    /// <summary>
    /// Look rate for a held device: a stick, a key pair. X is yaw, Y is pitch, in
    /// the mode's own units. Scaled by the rig's look speed and the frame time.
    /// </summary>
    public Vector2 Look;

    /// <summary>
    /// Look offset for a device that reports travel instead of a rate: a mouse.
    /// Already in radians for this frame, so the rig applies it unscaled. Kept
    /// apart from <see cref="Look"/> because one is a rate and the other a delta;
    /// mixing them makes mouse look frame-rate dependent.
    /// </summary>
    public Vector2 LookDelta;

    public bool Jump;
    public bool Sprint;
    public bool Grab;
    public bool Interact;
}

/// <summary>The simulation state the rig writes back to the element.</summary>
public struct PlayerBody
{
    public Vector3 Position;
    public Vector3 Velocity;
    public float Yaw;
    public bool Grounded;

    /// <summary>
    /// Velocity of the surface the player is standing on (a platform, a vehicle
    /// deck). Modes shape movement relative to it so carrier speed is not counted
    /// as the player's own.
    /// </summary>
    public Vector3 CarrierVelocity;

    /// <summary>
    /// Movement facing in radians when <see cref="HasMovementYaw"/> is set. XR sets
    /// it from the headset so stick movement follows where the player looks, while
    /// <see cref="Yaw"/> still turns the rig and hands.
    /// </summary>
    public float MovementYaw;

    public bool HasMovementYaw;

    /// <summary>
    /// Full body orientation when <see cref="HasOrientation"/> is set. A seated
    /// player inherits the seat's pitch, roll and yaw instead of standing upright;
    /// planar modes leave it false and use <see cref="Yaw"/> alone.
    /// </summary>
    public Quaternion Orientation;

    public bool HasOrientation;
}

/// <summary>Everything a mode or source may read without touching an element directly.</summary>
public readonly struct PlayerContext
{
    public PlayerContext(GameRoot root, IWorldElement owner, float deltaTime)
    {
        Root = root;
        Owner = owner;
        DeltaTime = deltaTime;
    }

    public GameRoot Root { get; }
    public IWorldElement Owner { get; }
    public float DeltaTime { get; }
}
