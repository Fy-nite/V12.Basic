using System;
using System.Numerics;
using MongoDB.Bson.Serialization.Attributes;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;

namespace V12.Basic.Player;

/// <summary>
/// A seat any player rig can occupy. The seat is the anchor: the rig switches to
/// <see cref="SeatMotionMode"/>, the body's physics simulation is suspended, and
/// the body is placed at the seat every tick until the player leaves.
///
/// The seat never moves the player by hand. It publishes a pose; the seated mode
/// turns that into an absolute <see cref="PlayerCommand"/>, and the body step
/// remains the only thing that writes the body.
///
/// Put the seat on a child of the carrier (a car chassis, a bench, a boat). For a
/// car, <c>V12.Vehicle</c> adds the driver seat and wires the vehicle's driver
/// gate to it.
/// </summary>
[ComponentEntry("GAMEPLAY", "Seat", SortOrder = 7, Icon = "chair")]
public sealed class SeatComponent : ComponentBase
{
    public override string Name => "Seat";
    public override string Description => "Anchors a player rig to a carrier";

    /// <summary>Body-centre height above the seat origin, world units.</summary>
    public float RiderHeight { get; set; } = 0.9f;

    /// <summary>Forward offset of the rider from the seat origin.</summary>
    public float RiderForward { get; set; }

    /// <summary>Lateral offset of the rider from the seat origin.</summary>
    public float RiderLateral { get; set; }

    /// <summary>How far to the seat's right the player is placed on exit.</summary>
    public float ExitSideOffset { get; set; } = 1.8f;

    /// <summary>How far behind the seat the player is placed on exit.</summary>
    public float ExitBackOffset { get; set; } = -0.35f;

    /// <summary>Mouse and stick look can turn the rider's head, not the carrier.</summary>
    public float ViewYawLimit { get; set; } = 2.2f;

    /// <summary>
    /// Player id occupying this seat on any peer, replicated so a second
    /// player cannot also anchor locally. <see cref="Occupant"/> is this peer's
    /// local rig only; this id is the cross-peer view (stamped by the host when
    /// it grants the carrier claim, echoed locally on enter). 0 = free (or a
    /// solo session with no assigned player id).
    /// </summary>
    [Sync]
    public long OccupantPlayerId;

    /// <summary>The rig currently anchored to this seat on this peer, or null.</summary>
    [BsonIgnore]
    public PlayerRigComponent? Occupant { get; private set; }

    [BsonIgnore]
    public bool IsOccupied => Occupant != null;

    /// <summary>Raised after a rig is anchored and placed.</summary>
    public event Action<SeatComponent, PlayerRigComponent>? Entered;

    /// <summary>Raised after the rig is released and placed beside the seat.</summary>
    public event Action<SeatComponent, PlayerRigComponent>? Exited;

    private IPlayerMotionMode? _previousMode;
    private IPlayerBodyStep? _previousBodyStep;

    /// <summary>World pose of the seat origin, or identity when detached.</summary>
    [BsonIgnore]
    public Matrix4x4 SeatWorldTransform => Owner?.WorldTransform ?? Matrix4x4.Identity;

    [BsonIgnore]
    public Vector3 SeatPosition => SeatWorldTransform.Translation;

    [BsonIgnore]
    public Quaternion SeatRotation
        => Matrix4x4.Decompose(SeatWorldTransform, out _, out var rotation, out _)
            ? (rotation == default ? Quaternion.Identity : rotation)
            : Quaternion.Identity;

    /// <summary>Where the rider body centre belongs this tick.</summary>
    [BsonIgnore]
    public Vector3 RiderWorldPosition
    {
        get
        {
            var rotation = SeatRotation;
            var offset = new Vector3(RiderLateral, RiderHeight, RiderForward);
            return SeatPosition + Vector3.Transform(offset, rotation);
        }
    }

    [BsonIgnore]
    public Quaternion RiderWorldRotation => SeatRotation;

    /// <summary>
    /// Anchors <paramref name="rig"/> to this seat. Fails when the seat is taken
    /// or the rig is not attached to an element.
    /// </summary>
    public bool TryEnter(PlayerRigComponent rig)
    {
        if (Occupant != null || rig.Owner == null || rig.MotionMode is SeatMotionMode)
            return false;

        _previousMode = rig.MotionMode;
        _previousBodyStep = rig.BodyStep;

        // A housed capsule must not push its carrier. Releasing the body also
        // keeps the rig on the plain kinematic path while it is seated.
        rig.PhysicsComponent?.SuspendSimulation();
        rig.ExternalVelocity = Vector3.Zero;
        rig.BodyStep = new KinematicBodyStep();

        Occupant = rig;
        // Only the peer that simulates the seat may stamp occupancy: a replica
        // writing it would race the host's arbitration (the host's local entry
        // would overwrite a client's occupant instead of being refused).
        if (SimulatesOwnElement)
            OccupantPlayerId = LocalPlayerIdFor(rig);
        rig.SetMotionMode(new SeatMotionMode(this));

        RiderPose(out var position, out var rotation);
        rig.Teleport(position, PlayerBodyPose.YawFrom(rotation));

        Entered?.Invoke(this, rig);
        return true;
    }

    /// <summary>Releases the occupant beside the seat and resumes its physics.</summary>
    public void Exit()
    {
        if (Occupant is not { } rig)
            return;

        if (OccupantPlayerId == LocalPlayerIdFor(rig) && SimulatesOwnElement)
            OccupantPlayerId = 0;

        Occupant = null;

        if (_previousMode is { } previous)
            rig.SetMotionMode(previous);
        else
            rig.SetMotionMode(new WalkMotionMode { MoveSpeed = rig.MoveSpeed });

        // A physics step points at the body that suspension destroyed, so start
        // from the kinematic step; the rig swaps in a fresh physics step once
        // ResumeSimulation recreates the backend body. A rig with no physics
        // body can safely take its custom step back.
        rig.BodyStep = rig.PhysicsComponent is null && _previousBodyStep is not null
            ? _previousBodyStep
            : new KinematicBodyStep();

        var rotation = SeatRotation;
        float yaw = PlayerBodyPose.YawFrom(rotation);
        var yawRotation = Quaternion.CreateFromYawPitchRoll(yaw, 0f, 0f);
        var offset = new Vector3(ExitSideOffset, RiderHeight, ExitBackOffset);
        var exitPosition = SeatPosition + Vector3.Transform(offset, yawRotation);

        // Place the element first: ResumeSimulation creates the next backend
        // body from the element transform on the following physics tick.
        rig.Teleport(exitPosition, yaw);
        rig.PhysicsComponent?.ResumeSimulation();
        Exited?.Invoke(this, rig);
        _previousMode = null;
        _previousBodyStep = null;
    }

    /// <summary>
    /// True when this peer is the simulating user for the seat element. Occupancy
    /// is replicated state owned by that peer; every other peer reads it.
    /// </summary>
    [BsonIgnore]
    public bool SimulatesOwnElement
    {
        get
        {
            var root = GameRoot.Instance;
            var world = Owner is { } owner ? root?.GetWorldForElement(owner) : null;
            var session = world is not null ? root!.FindWorldSession(world) : null;
            return session is null || session.IsSimulatedLocally(Owner!);
        }
    }

    /// <summary>The session player id of the peer running <paramref name="rig"/>
    /// (0 in solo/no-link sessions, where occupancy needs no arbitration).</summary>
    public static long LocalPlayerIdFor(PlayerRigComponent rig)
    {
        var root = GameRoot.Instance;
        var world = rig.Owner is { } owner ? root?.GetWorldForElement(owner) : null;
        return world is not null ? root!.FindWorldSession(world)?.LocalPlayerId ?? 0L : 0L;
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (Occupant is not null)
            Exit();

        base.OnDetach(worldElement);
    }

    /// <summary>Rider pose including the seat's own rotation, no head turn.</summary>
    public void RiderPose(out Vector3 position, out Quaternion rotation)
    {
        rotation = SeatRotation;
        position = RiderWorldPosition;
    }

    public override IWorldElement BuildUI() => new Element();
}

/// <summary>
/// Seated base motion. It emits the seat pose as an absolute command, turns the
/// rider's view with look input, and never integrates movement of its own.
/// </summary>
public sealed class SeatMotionMode : IPlayerMotionMode
{
    private readonly SeatComponent _seat;
    private float _viewYaw;

    public SeatMotionMode(SeatComponent seat)
    {
        _seat = seat ?? throw new ArgumentNullException(nameof(seat));
    }

    public string Name => "seated";

    public SeatComponent Seat => _seat;

    /// <summary>Rider head yaw relative to the carrier, radians.</summary>
    public float ViewYaw => _viewYaw;

    public void Enter(in PlayerContext context, ref PlayerBody body)
    {
        _viewYaw = 0f;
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
        float lookSpeed = context.Owner.GetComponent<PlayerRigComponent>()?.LookSpeed ?? 1.6f;

        if (intent.Look.X != 0f || intent.LookDelta.X != 0f)
        {
            _viewYaw -= intent.Look.X * lookSpeed * context.DeltaTime + intent.LookDelta.X;
            _viewYaw = Math.Clamp(_viewYaw, -_seat.ViewYawLimit, _seat.ViewYawLimit);
        }

        _seat.RiderPose(out var position, out var seatRotation);

        // Head turn is local to the carrier, so a look to the right in a rolled
        // car still turns around the seat's own up axis.
        var headTurn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, _viewYaw);
        var rotation = headTurn * seatRotation;

        body.Velocity = Vector3.Zero;
        body.Grounded = true;

        command.Position = position;
        command.HasPosition = true;
        command.Orientation = rotation;
        command.HasOrientation = true;
        command.DesiredVelocity = Vector3.Zero;
        command.Force = Vector3.Zero;
        command.Impulse = Vector3.Zero;
        command.PositionOffset = Vector3.Zero;
        command.Jump = false;
    }
}
