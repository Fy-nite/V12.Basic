using System.Numerics;

namespace V12.Basic.Player;

/// <summary>
/// What a motion mode asks the body to do this tick. Modes never write a
/// position; a body step turns this into movement, so a kinematic capsule and a
/// physics character controller can share the same mode.
/// </summary>
public struct PlayerCommand
{
    /// <summary>Horizontal velocity for a walking/flying mode. Y is usually zero.</summary>
    public Vector3 DesiredVelocity;

    /// <summary>Continuous force for a physics body, in newtons.</summary>
    public Vector3 Force;

    /// <summary>Instantaneous impulse, in kg*m/s.</summary>
    public Vector3 Impulse;

    /// <summary>
    /// Physical movement for this tick: room-scale headset travel, a teleport, a
    /// scripted step. A position change, not a velocity, and the body step is
    /// still the only thing that writes the pose.
    /// </summary>
    public Vector3 PositionOffset;

    /// <summary>
    /// Absolute body position for this tick, when <see cref="HasPosition"/> is
    /// set. A seat writes the pose it is anchored to; the step places the body
    /// there instead of integrating the command.
    /// </summary>
    public Vector3 Position;

    public bool HasPosition;

    /// <summary>
    /// Absolute body orientation for this tick, when <see cref="HasOrientation"/>
    /// is set. Seated motion passes the carrier's full rotation through here.
    /// </summary>
    public Quaternion Orientation;

    public bool HasOrientation;

    public bool Jump;
}

/// <summary>
/// Turns a <see cref="PlayerCommand"/> into a <see cref="PlayerBody"/>. The rig
/// calls <see cref="Read"/> before the mode (so the mode sees the current body)
/// and <see cref="Apply"/> after it (so the step sees the command). One step is
/// active on a rig; this is the only thing that writes the body position.
/// </summary>
public interface IPlayerBodyStep
{
    /// <summary>
    /// True when this step also writes the owner element transform. Physics steps
    /// return false because the physics system syncs a simulated body's element
    /// after the step, and a second writer would fight it with a stale pose.
    /// </summary>
    bool WritesBodyTransform => true;

    /// <summary>Copies the backend's current state into the body, before the mode runs.</summary>
    void Read(in PlayerContext context, ref PlayerBody body);

    /// <summary>Applies the command to the backend and updates the body for this tick.</summary>
    void Apply(in PlayerContext context, in PlayerCommand command, ref PlayerBody body);
}
