using System;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Diagnostics;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Player;

/// <summary>
/// One local player, one intent pipeline, one input source and one motion mode.
///
/// This is the composition root the samples should use instead of every
/// controller binding its own actions and moving its own body:
///
/// <code>
/// input source -> PlayerIntent -> motion mode -> PlayerBody -> element transform
/// </code>
///
/// The source is exclusive (desktop, XR, remote, replay or null) and the mode is
/// exclusive (walk, fly, swim, climb, seated, vehicle). Additive behaviour such
/// as gravity providers, pose IK and grab belongs in separate features that read
/// the intent and body but never write the body.
///
/// Only one <see cref="PlayerRigComponent"/> should drive a local player. Remote
/// players use a <see cref="RemoteInputSource"/> on the owning machine rather
/// than a second local rig.
/// </summary>
[ComponentEntry("GAMEPLAY", "Player Rig", SortOrder = 4, Icon = "person-running", ExclusiveGroup = "PlayerMotion")]
public sealed class PlayerRigComponent : ComponentBase
{
    private bool _attached;

    public override string Name => "Player Rig";
    public override string Description => "One intent pipeline, one input source, one motion mode";

    /// <summary>The intent sampled this frame, for features that read but do not write.</summary>
    public PlayerIntent Intent { get; private set; }

    /// <summary>The body the active mode writes. Layout code should treat this as read-only.</summary>
    public PlayerBody Body { get; private set; }

    /// <summary>The one active intent source, or null when nothing drives the rig.</summary>
    public IPlayerInputSource? InputSource { get; private set; }

    /// <summary>The one active base motion, or null when the rig is idle.</summary>
    public IPlayerMotionMode? MotionMode { get; private set; }

    /// <summary>
    /// Turns the command into movement. Defaults to a planar kinematic step;
    /// <see cref="PhysicsBody"/> swaps in a physics step for the owner's body.
    /// </summary>
    public IPlayerBodyStep BodyStep { get; set; } = new KinematicBodyStep();

    /// <summary>Use the owner's <see cref="PhysicsBodyComponent"/> for movement.</summary>
    public bool PhysicsBody { get; set; }

    public float JumpSpeed { get; set; } = 5f;

    /// <summary>
    /// Velocity the player should inherit from a carrier (a moving platform, a
    /// vehicle deck) for this tick. Additive: the mode still decides how the
    /// player moves, and the body step still resolves it.
    /// </summary>
    public Vector3 ExternalVelocity { get; set; }

    /// <summary>
    /// How much of the player's own input reaches the body this tick, 0..1.
    /// 1 is normal control. Anchored climbing sets it low so the grab
    /// constraint, not the stick, owns the body; a cutscene or a seat can do the
    /// same. Jump is suppressed below 0.5 because "jump while hanging" is not a
    /// move the player asked for.
    /// </summary>
    public float InputAuthority { get; set; } = 1f;

    /// <summary>The physics body behind the active step, when there is one.</summary>
    public PhysicsBodyComponent? PhysicsComponent => Owner?.GetComponent<PhysicsBodyComponent>();

    /// <summary>The backend body for the owner, or null for a kinematic rig.</summary>
    public IPhysicsBody? Physics => PhysicsComponent?.Body;

    /// <summary>True when the active source is the XR controllers.</summary>
    public bool IsXr => InputSource is AutoInputSource auto ? auto.IsXr : InputSource?.Name == "xr";

    /// <summary>
    /// Raised after a reset returned the body to spawn. A game resets its own
    /// world state here; the player is already back.
    /// </summary>
    public event Action? ResetRequested;

    private Vector3 _spawnPosition;
    private float _spawnYaw;
    private bool _spawnSeeded;
    private Vector3 _trackedOffset;
    private bool _hasMovementYaw;
    private float _movementYaw;

    /// <summary>The backend body the current physics step was built for, or null
    /// when the active step was supplied in code. If the physics system recreates
    /// the body (snapshot replacement on a client, suspend/resume), the captured
    /// body goes stale and the step must be rebuilt against the new one.</summary>
    private IPhysicsBody? _stepBody;

    /// <summary>Use the XR controllers as the intent source. Ignored when a source is set in code.</summary>
    public bool XrInput { get; set; }

    /// <summary>Use the keyboard and mouse as the intent source.</summary>
    public bool DesktopInput { get; set; }

    /// <summary>
    /// Use XR when the host reports tracking, desktop otherwise. Still one
    /// exclusive source; this is the flag a sample that runs on both uses.
    /// </summary>
    public bool AutoInput { get; set; }

    /// <summary>Use no input, for a server or a deterministic test.</summary>
    public bool NullInput { get; set; }

    /// <summary>Use the planar <see cref="WalkMotionMode"/> when no mode is set in code.</summary>
    public bool Walk { get; set; }

    /// <summary>
    /// Use the local gravity direction as up instead of world Y, for a player
    /// standing on a planet. Selects <see cref="SphericalWalkMotionMode"/> and
    /// <see cref="GravityAlignedBodyStep"/>: walking follows the curvature, the
    /// view rig tilts with the surface, and jump is away from the ground instead
    /// of along +Y. Falls back to world up while gravity is zero.
    ///
    /// Set it in WorldML as <c>GravityAligned="True"</c>. Choosing a motion mode
    /// or body step in code still wins.
    /// </summary>
    public bool GravityAligned { get; set; }

    public float MoveSpeed { get; set; } = 3.2f;
    public float LookSpeed { get; set; } = 1.6f;

    /// <summary>Right-stick rest noise ignored by the XR smooth turn.</summary>
    public float LookDeadzone { get; set; } = 0.22f;

    /// <summary>Radians of yaw per pixel of mouse travel.</summary>
    public float MouseSensitivity { get; set; } = 0.0024f;

    /// <summary>Build marker logged once, so a stale assembly is obvious in the log.</summary>
    public const string Revision = "player-rig-3";

    /// <summary>Pitch limit in radians, so a mouse cannot flip the view.</summary>
    public float PitchLimit { get; set; } = 1.15f;

    /// <summary>Body falls below this Y and the rig returns to spawn.</summary>
    public float FallResetHeight { get; set; } = -8f;

    /// <summary>
    /// Enable the out-of-bounds reset. Off keeps the rig wherever physics leaves
    /// it: use it for a sandbox, a free-fall test, or a game that respawns on its
    /// own terms. The thresholds below stay authored, so turning this back on
    /// restores the previous behaviour without retuning anything.
    /// </summary>
    public bool FallReset { get; set; } = true;

    /// <summary>
    /// Distance from spawn past which the rig returns the body to spawn. Only
    /// used with <see cref="GravityAligned"/>: on a planet the far side is
    /// legitimately below any authored Y floor, so the height check would
    /// teleport a player who walked over a pole. Zero (the default) disables the
    /// check; set it to catch a player drifting into space.
    /// </summary>
    public float FallResetDistance { get; set; }

    /// <summary>
    /// View pitch in radians, owned here because look is part of the local player
    /// and a camera should not be a second look authority. Modes read it from the
    /// rig; presentation applies it.
    /// </summary>
    public float ViewPitch { get; private set; }

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);

        // The body is simulated in world space, so the rig seeds and stores world
        // poses; the element keeps its parent-local transform.
        var worldRotation = Quaternion.Identity;
        if (Matrix4x4.Decompose(worldElement.WorldTransform, out _, out var decomposed,
                out var worldPosition))
            worldRotation = decomposed;
        else
            worldPosition = worldElement.LocalTransform.Position;

        var body = Body;
        body.Position = worldPosition;

        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, worldRotation);
        body.Yaw = MathF.Atan2(-forward.X, -forward.Z);

        _spawnPosition = worldPosition;
        _spawnYaw = body.Yaw;
        _spawnSeeded = false;

        SeedSpawn(worldElement, force: false);

        GameRoot.Log?.Information(
            $"[PlayerRig] {Revision} forward=-Z body='{worldElement.Name}'");

        WarnIfUnsupportedParent(worldElement);

        _attached = true;

        ConfigureDefaults(worldElement);

        if (MotionMode is not null && GameRoot.Instance is not null)
        {
            var context = Context(worldElement, 0f);
            MotionMode.Enter(context, ref body);
        }

        Body = body;
    }

    /// <summary>
    /// A player tree may sit anywhere: at the world root, under a planet group, or
    /// inside a moving platform. The physics system creates and reads bodies in
    /// world space and converts to the element's local pose, so nesting is
    /// supported. The one case that cannot be represented is a parent whose world
    /// matrix has shear or a mirror, because no local pose can reproduce it.
    /// </summary>
    private void WarnIfUnsupportedParent(IWorldElement worldElement)
    {
        if (!PhysicsBody || worldElement.Parent is null)
            return;

        if (ElementSpace.HasInvertibleAncestry(worldElement))
            return;

        GameRoot.Log?.Warning(
            "[PlayerRig] body '{Body}' is nested under '{Parent}', whose transform has shear or a mirror. " +
            "Physics runs in world space and the element pose cannot reproduce that parent; " +
            "keep the player under a rigid (translate/rotate/uniform-scale) parent.",
            worldElement.Name, worldElement.Parent?.Name);
    }

    /// <summary>
    /// Builds the default source and mode from the WorldML flags, but only when
    /// code has not already supplied one. This keeps a scene declarative:
    /// <c>&lt;Component type="PlayerRigComponent" XrInput="True" Walk="True" /&gt;</c>
    /// </summary>
    private void ConfigureDefaults(IWorldElement owner)
    {
        if (InputSource is null)
        {
            if (XrInput)
                InputSource = new XrInputSource { TurnDeadzone = LookDeadzone };
            else if (DesktopInput)
                InputSource = new DesktopInputSource { MouseSensitivity = MouseSensitivity };
            else if (AutoInput)
                InputSource = new AutoInputSource
                {
                    TurnDeadzone = LookDeadzone,
                    MouseSensitivity = MouseSensitivity,
                };
            else if (NullInput)
                InputSource = NullInputSource.Instance;
        }

        if (MotionMode is null && Walk)
        {
            MotionMode = GravityAligned
                ? new SphericalWalkMotionMode
                {
                    MoveSpeed = MoveSpeed,
                    LookSpeed = LookSpeed,
                }
                : new WalkMotionMode
                {
                    MoveSpeed = MoveSpeed,
                    LookSpeed = LookSpeed,
                };
        }

        if (PhysicsBody)
            ResolvePhysicsStep(owner);
    }

    /// <summary>
    /// Picks the physics step for the owner's body kind. A character controller
    /// takes velocity; a dynamic capsule takes a capped impulse so contacts and
    /// carried platforms still act on it. With <see cref="GravityAligned"/> both
    /// use the body's own up instead of world Y.
    /// </summary>
    private void ResolvePhysicsStep(IWorldElement owner)
    {
        if (owner.GetComponent<PhysicsBodyComponent>()?.Body is not { } physicsBody)
            return;

        // A step supplied in code wins (it never sets _stepBody). A step we
        // resolved earlier is rebuilt when the backend body instance changes:
        // the physics system recreates bodies across a snapshot replacement
        // (clients) and suspend/resume, and a step holding the old body reads
        // grounded/velocity from a dead body forever.
        if (BodyStep is not KinematicBodyStep &&
            (_stepBody is null || ReferenceEquals(_stepBody, physicsBody)))
            return;

        bool character = physicsBody.IsCharacterController;

        BodyStep = GravityAligned
            ? new GravityAlignedBodyStep(physicsBody, character) { JumpSpeed = JumpSpeed }
            : character
                ? new PhysicsCharacterBodyStep(physicsBody) { JumpSpeed = JumpSpeed }
                : new PhysicsDynamicBodyStep(physicsBody) { JumpSpeed = JumpSpeed };
        _stepBody = physicsBody;
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        var body = Body;
        if (MotionMode is not null && GameRoot.Instance is not null)
        {
            var context = Context(worldElement, 0f);
            MotionMode.Exit(context, ref body);
        }
        Body = body;

        MotionMode = null;
        InputSource = null;
        _attached = false;

        base.OnDetach(worldElement);
    }

    /// <summary>Replaces the active source. One source at a time, by design.</summary>
    public void SetInputSource(IPlayerInputSource? source)
    {
        InputSource = source;
    }

    /// <summary>Switches the motion mode, exiting the old one before entering the new one.</summary>
    public void SetMotionMode(IPlayerMotionMode? mode)
    {
        if (ReferenceEquals(mode, MotionMode))
            return;

        if (_attached && Owner is { } owner && GameRoot.Instance is not null)
        {
            var body = Body;
            var context = Context(owner, 0f);
            MotionMode?.Exit(context, ref body);
            MotionMode = mode;
            MotionMode?.Enter(context, ref body);
            Body = body;
        }
        else
        {
            MotionMode = mode;
        }
    }

    public override void Update(float deltaTime)
    {
        if (!_attached || Owner is not { } owner || GameRoot.Instance is null)
            return;

        using var _zone = V12Profiler.BeginZone("Physics.PlayerRig.Update", V12Profiler.Colors.Physics);

        SeedSpawn(owner, force: true);

        var context = Context(owner, deltaTime);

        // A physics component can attach after the rig, so resolve the step
        // lazily instead of failing the first frame.
        if (PhysicsBody)
            ResolvePhysicsStep(owner);

        // Sources only fill intent. Starting from default means a source that
        // does not mention a button leaves it released this frame.
        var intent = default(PlayerIntent);
        using (V12Profiler.BeginZone("Physics.PlayerRig.SampleInput", V12Profiler.Colors.Physics))
            InputSource?.Sample(context, ref intent);

        // Authority is applied to the intent, before any mode sees it, so every
        // motion mode yields the same way without knowing why.
        if (InputAuthority < 1f)
        {
            float authority = Math.Clamp(InputAuthority, 0f, 1f);
            intent.Move *= authority;
            if (authority < 0.5f)
                intent.Jump = false;
        }

        Intent = intent;

        // Look is part of the local player. The mode turns the body; the rig keeps
        // the view pitch, so a camera never becomes a second look authority.
        if (intent.Look.Y != 0f || intent.LookDelta.Y != 0f)
        {
            ViewPitch = Math.Clamp(
                ViewPitch - intent.Look.Y * LookSpeed * deltaTime - intent.LookDelta.Y,
                -PitchLimit,
                PitchLimit);
        }

        var body = Body;
        var command = default(PlayerCommand);

        // The carrier is a property of the surface, not a push: hand it to the
        // mode so input and friction only act on the player's own velocity.
        body.CarrierVelocity = ExternalVelocity;

        // Read first so the mode sees the backend's current position, velocity
        // and grounded state. Apply after, so the step sees the command.
        using (V12Profiler.BeginZone("Physics.PlayerRig.BodyStepRead", V12Profiler.Colors.Physics))
            BodyStep.Read(context, ref body);
        body.MovementYaw = _movementYaw;
        body.HasMovementYaw = _hasMovementYaw;
        using (V12Profiler.BeginZone("Physics.PlayerRig.MotionMode", V12Profiler.Colors.Physics))
            MotionMode?.Tick(context, intent, ref body, ref command);

        // Tracked room-scale movement is a position change, not a velocity.
        if (_trackedOffset != Vector3.Zero)
        {
            command.PositionOffset += _trackedOffset;
            _trackedOffset = Vector3.Zero;
        }

        using (V12Profiler.BeginZone("Physics.PlayerRig.BodyStepApply", V12Profiler.Colors.Physics))
            BodyStep.Apply(context, command, ref body);

        Body = body;

        PublishOrientation(owner, body);

        if (HasFallen(body.Position))
        {
            ResetToSpawn();
            return;
        }

        // A physics body's element is synced by the physics system from the pose
        // it just stepped. Writing it here would overwrite that with a stale read.
        // The body pose is world-space; the element transform is parent-local
        // (the scene lives under the world's root element and floating-origin
        // rebases move that root), so convert before writing.
        if (BodyStep.WritesBodyTransform)
            WriteElementPose(owner, body.Position, PlayerBodyPose.RotationOf(body));
    }

    /// <summary>
    /// Reads the view orientation back onto the element. A planar walk publishes
    /// yaw; a surface-aligned or seated mode publishes the full orientation.
    /// Presentation children (camera, XR origin, capsule mesh) hang off the body
    /// element, so this is what makes them turn and tilt.
    ///
    /// The element carries the *view* rotation, never the capsule's contact
    /// rotation: a dynamic body that is unlocked still gets the surface
    /// orientation on the backend, but the element is written here so the camera
    /// cannot roll from contacts.
    /// </summary>
    private static void PublishOrientation(IWorldElement owner, in PlayerBody body)
    {
        if (owner.GetComponent<PhysicsBodyComponent>() is not { Body: { } physics })
            return;

        var rotation = body.HasOrientation
            ? body.Orientation
            : Quaternion.CreateFromYawPitchRoll(body.Yaw, 0f, 0f);

        var local = owner.LocalTransform;
        if (ElementSpace.TryWorldToLocal(owner, ElementSpace.WorldPosition(owner),
                rotation, out _, out var localRotation))
            local.Rotation = localRotation;
        else
            local.Rotation = rotation;

        owner.LocalTransform = local;

        // An unlocked dynamic body also takes the surface orientation, so its
        // capsule matches the ground. A locked body keeps contacts out of the
        // view entirely.
        if (body.HasOrientation && !physics.LockRotation)
            physics.Rotation = rotation;
    }

    /// <summary>
    /// Whether the body has left the playable area and should go back to spawn.
    /// A planar rig falls below a Y floor; a gravity-aligned rig cannot use that
    /// test, because the far side of a planet sits below any sane Y floor, so it
    /// measures distance from spawn instead.
    /// </summary>
    private bool HasFallen(Vector3 position)
    {
        if (!FallReset)
            return false;

        if (!GravityAligned)
            return position.Y < FallResetHeight;

        return FallResetDistance > 0f
               && Vector3.Distance(position, _spawnPosition) > FallResetDistance;
    }

    /// <summary>
    /// Adds physical movement tracked by the headset for this tick. The next rig
    /// tick folds it into the command, so the body step stays the only writer.
    /// </summary>
    public void AddTrackedOffset(Vector3 offset) => _trackedOffset += offset;

    /// <summary>
    /// Sets the facing used for movement. XR passes the head yaw so stick input is
    /// relative to where the player looks; null falls back to the body yaw. This
    /// does not turn the rig; <see cref="PlayerBody.Yaw"/> still does that.
    /// </summary>
    public void SetMovementYaw(float? yaw)
    {
        if (yaw.HasValue)
        {
            _movementYaw = yaw.Value;
            _hasMovementYaw = true;
        }
        else
        {
            _hasMovementYaw = false;
        }
    }

    /// <summary>
    /// Returns the player to the spawn pose and clears velocity, pitch and any
    /// queued tracked movement. Raises <see cref="ResetRequested"/> afterwards so
    /// a game can reset its own state.
    /// </summary>
    private void SeedSpawn(IWorldElement owner, bool force)
    {
        if (_spawnSeeded)
            return;

        // Spawn is a world pose: the body lives in world space, while the element
        // is parent-local. An authored tree under a planet group therefore seeds
        // from where the player actually stands.
        var world = owner.WorldTransform;
        if (!Matrix4x4.Decompose(world, out _, out var worldRotation, out var worldPosition))
        {
            worldPosition = owner.LocalTransform.Position;
            worldRotation = owner.LocalTransform.Rotation;
        }

        if (!force && worldPosition == Vector3.Zero && worldRotation == Quaternion.Identity)
            return;

        _spawnPosition = worldPosition;
        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, worldRotation);
        _spawnYaw = MathF.Atan2(-forward.X, -forward.Z);

        var body = Body;
        body.Position = _spawnPosition;
        body.Yaw = _spawnYaw;
        body.HasOrientation = false;
        Body = body;

        if (Physics is { } physics)
        {
            physics.Position = _spawnPosition;
            physics.Rotation = Quaternion.CreateFromYawPitchRoll(_spawnYaw, 0f, 0f);
        }

        _spawnSeeded = true;
    }

    /// <summary>
    /// Places the body immediately without waiting for a mode transition. Use it
    /// for entering or leaving a seat, a scripted reveal or a checkpoint. The
    /// active body step still owns the next tick; this only seeds the pose.
    /// <paramref name="position"/> is a world position.
    /// </summary>
    public void Teleport(Vector3 position, float yaw)
    {
        if (!_attached || Owner is not { } owner)
            return;

        var body = Body;
        body.Position = position;
        body.Velocity = Vector3.Zero;
        body.Yaw = yaw;
        body.HasOrientation = false;
        _trackedOffset = Vector3.Zero;

        var rotation = Quaternion.CreateFromYawPitchRoll(yaw, 0f, 0f);
        if (Physics is { } physics)
        {
            physics.Position = position;
            physics.Rotation = rotation;
            physics.LinearVelocity = Vector3.Zero;
            physics.AngularVelocity = Vector3.Zero;
        }

        Body = body;

        if (BodyStep.WritesBodyTransform)
            WriteElementPose(owner, position, rotation);
    }

    public void ResetToSpawn()
    {
        if (!_attached || !_spawnSeeded || Owner is not { } owner)
            return;

        ViewPitch = 0f;
        _trackedOffset = Vector3.Zero;
        ExternalVelocity = Vector3.Zero;

        var body = Body;
        body.Position = _spawnPosition;
        body.Velocity = Vector3.Zero;
        body.Yaw = _spawnYaw;
        body.HasOrientation = false;

        var rotation = Quaternion.CreateFromYawPitchRoll(_spawnYaw, 0f, 0f);
        if (Physics is { } physics)
        {
            physics.Position = _spawnPosition;
            physics.Rotation = rotation;
            physics.LinearVelocity = Vector3.Zero;
            physics.AngularVelocity = Vector3.Zero;
        }

        Body = body;

        if (BodyStep.WritesBodyTransform)
            WriteElementPose(owner, _spawnPosition, rotation);

        ResetRequested?.Invoke();
    }

    /// <summary>Writes a world pose into the element's parent-local transform.</summary>
    private static void WriteElementPose(IWorldElement element, Vector3 worldPosition,
        Quaternion worldRotation)
    {
        var local = element.LocalTransform;

        if (ElementSpace.TryWorldToLocal(element, worldPosition, worldRotation,
                out var localPosition, out var localRotation))
        {
            local.Position = localPosition;
            local.Rotation = localRotation;
        }
        else
        {
            local.Position = worldPosition;
            local.Rotation = worldRotation;
        }

        element.LocalTransform = local;
    }

    /// <summary>
    /// Moves the rig to a world position and clears its velocity. Used when a
    /// networked session hands the player its spawn, so two peers do not start
    /// inside each other on the scene's authored position.
    /// </summary>
    public void Teleport(Vector3 position)
    {
        if (!_attached || Owner is not { } owner)
            return;

        var body = Body;
        body.Position = position;
        body.Velocity = Vector3.Zero;
        body.HasOrientation = false;

        if (Physics is { } physics)
        {
            physics.Position = position;
            physics.LinearVelocity = Vector3.Zero;
            physics.AngularVelocity = Vector3.Zero;
        }

        Body = body;
        _spawnPosition = position;

        TRS local = owner.LocalTransform;
        if (ElementSpace.TryWorldToLocal(owner, position, Quaternion.Identity, out var localPosition, out _))
            local.Position = localPosition;
        else
            local.Position = position;
        owner.LocalTransform = local;
    }

    private static PlayerContext Context(IWorldElement owner, float deltaTime)
        => new(GameRoot.Instance ?? throw new InvalidOperationException("No active GameRoot."),
               owner,
               deltaTime);

    public override IWorldElement BuildUI() => new Element();
}
