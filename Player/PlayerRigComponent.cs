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
    /// View pitch in radians, owned here because look is part of the local player
    /// and a camera should not be a second look authority. Modes read it from the
    /// rig; presentation applies it.
    /// </summary>
    public float ViewPitch { get; private set; }

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);

        TRS local = worldElement.LocalTransform;
        var body = Body;
        body.Position = local.Position;

        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, local.Rotation);
        body.Yaw = MathF.Atan2(-forward.X, -forward.Z);

        _spawnPosition = local.Position;
        _spawnYaw = body.Yaw;
        _spawnSeeded = false;

        SeedSpawn(worldElement, force: false);

        GameRoot.Log?.Information(
            $"[PlayerRig] {Revision} forward=-Z body='{worldElement.Name}'");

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
            MotionMode = new WalkMotionMode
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
    /// carried platforms still act on it.
    /// </summary>
    private void ResolvePhysicsStep(IWorldElement owner)
    {
        // A step supplied in code wins; only the default kinematic step is
        // replaced by the owner's physics body.
        if (BodyStep is not KinematicBodyStep)
            return;

        if (owner.GetComponent<PhysicsBodyComponent>()?.Body is not { } physicsBody)
            return;

        BodyStep = physicsBody.IsCharacterController
            ? new PhysicsCharacterBodyStep(physicsBody) { JumpSpeed = JumpSpeed }
            : new PhysicsDynamicBodyStep(physicsBody) { JumpSpeed = JumpSpeed };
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

        if (body.Position.Y < FallResetHeight)
        {
            ResetToSpawn();
            return;
        }

        // A physics body's element is synced by the physics system from the pose
        // it just stepped. Writing it here would overwrite that with a stale read.
        if (BodyStep.WritesBodyTransform)
        {
            TRS local = owner.LocalTransform;
            owner.LocalTransform = new TRS(body.Position, PlayerBodyPose.RotationOf(body), local.Scale);
        }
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

        var local = owner.LocalTransform;
        if (!force && local.Position == Vector3.Zero && local.Rotation == Quaternion.Identity)
            return;

        _spawnPosition = local.Position;
        Vector3 forward = Vector3.Transform(-Vector3.UnitZ, local.Rotation);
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
        {
            TRS local = owner.LocalTransform;
            owner.LocalTransform = new TRS(position, rotation, local.Scale);
        }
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
        {
            TRS local = owner.LocalTransform;
            owner.LocalTransform = new TRS(_spawnPosition, rotation, local.Scale);
        }

        ResetRequested?.Invoke();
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
        owner.LocalTransform = new TRS(position, local.Rotation, local.Scale);
    }

    private static PlayerContext Context(IWorldElement owner, float deltaTime)
        => new(GameRoot.Instance ?? throw new InvalidOperationException("No active GameRoot."),
               owner,
               deltaTime);

    public override IWorldElement BuildUI() => new Element();
}
