namespace V12.Basic.Player;

/// <summary>
/// The exclusive base motion for a rig: walk, fly, swim, climb, seated, vehicle.
/// Only one is active; a transition calls <see cref="Exit"/> then
/// <see cref="Enter"/> on the next mode. Additive behaviour (gravity providers,
/// IK, grab) belongs in separate features, not here.
/// </summary>
public interface IPlayerMotionMode
{
    string Name { get; }

    void Enter(in PlayerContext context, ref PlayerBody body);

    void Tick(
        in PlayerContext context,
        in PlayerIntent intent,
        ref PlayerBody body,
        ref PlayerCommand command);

    void Exit(in PlayerContext context, ref PlayerBody body);
}
