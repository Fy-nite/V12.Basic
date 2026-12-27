using System;

namespace V12.Basic.Player;

/// <summary>
/// Turns a body to follow a tracked head's heading with a comfort cone: small
/// left/right looks inside <see cref="DeadzoneDegrees"/> leave the body still
/// (the neck carries the turn), and past the cone the body turns to keep the
/// head at the cone's edge. <see cref="OffsetYaw"/> is a body-frame yaw offset
/// relative to the rig's base heading; the camera carrier never reads it, so
/// the body can face the view without rotating the view itself.
/// </summary>
public sealed class HeadFacingFollower
{
    /// <summary>Half-angle of the look cone around the body that does not turn it, in degrees.</summary>
    public float DeadzoneDegrees { get; set; } = 30f;

    /// <summary>Maximum turn rate of the body toward the cone edge, in degrees per second.</summary>
    public float FollowDegreesPerSecond { get; set; } = 180f;

    /// <summary>Current body yaw offset in radians relative to the rig's base heading.</summary>
    public float OffsetYaw { get; private set; }

    /// <summary>Forgets the offset, e.g. on respawn or when a new avatar is bound.</summary>
    public void Reset() => OffsetYaw = 0f;

    /// <summary>
    /// Advances the follower for one frame from the head's heading expressed in
    /// the body frame (radians, positive is a left turn) and returns the body
    /// offset to apply in that same frame.
    /// </summary>
    public float Follow(float headYaw, float deltaTime)
    {
        float deadzone = Math.Clamp(DeadzoneDegrees, 0f, 180f) * (MathF.PI / 180f);
        float relative = WrapAngle(headYaw - OffsetYaw);
        float target = OffsetYaw;
        if (relative > deadzone)
            target = headYaw - deadzone;
        else if (relative < -deadzone)
            target = headYaw + deadzone;
        return OffsetYaw = MoveTowards(OffsetYaw, target, MaxStep(deltaTime));
    }

    /// <summary>Brings the offset back to centre, e.g. on desktop or while seated.</summary>
    public float Recenter(float deltaTime) =>
        OffsetYaw = MoveTowards(OffsetYaw, 0f, MaxStep(deltaTime));

    private float MaxStep(float deltaTime)
    {
        float degrees = MathF.Max(0f, FollowDegreesPerSecond) * MathF.Max(0f, deltaTime);
        return degrees * (MathF.PI / 180f);
    }

    private static float MoveTowards(float current, float target, float maxStep)
    {
        float delta = WrapAngle(target - current);
        if (maxStep <= 0f)
            return current;
        if (MathF.Abs(delta) <= maxStep)
            return WrapAngle(target);
        return WrapAngle(current + MathF.CopySign(maxStep, delta));
    }

    /// <summary>Wraps an angle in radians to (-pi, pi].</summary>
    public static float WrapAngle(float radians)
    {
        if (!float.IsFinite(radians))
            return 0f;
        float wrapped = (radians + MathF.PI) % (2f * MathF.PI);
        if (wrapped < 0f)
            wrapped += 2f * MathF.PI;
        return wrapped - MathF.PI;
    }
}
