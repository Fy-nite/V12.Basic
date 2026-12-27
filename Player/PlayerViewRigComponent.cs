using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Scene;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Diagnostics;
using V12.Core.Input;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Player;

/// <summary>
/// Presentation for a split player: the floor rig that carries the desktop camera
/// and the XR origin follows a separate physics body.
///
/// It reads the body and the rig's yaw/pitch and writes only the floor rig, never
/// the body. Room-scale headset travel is handed to the rig as a tracked offset,
/// so the body step remains the only writer of the simulated pose.
/// </summary>
[ComponentEntry("GAMEPLAY", "Player View Rig", SortOrder = 6, Icon = "eye")]
public sealed class PlayerViewRigComponent : ComponentBase
{
    /// <summary>Element that owns the <see cref="PlayerRigComponent"/> and the body.</summary>
    public string BodyElementName { get; set; } = "PlayerBody";

    public string DesktopCameraName { get; set; } = "DesktopCamera";

    /// <summary>Desktop camera height above the floor rig.</summary>
    public float EyeHeight { get; set; } = 1.6f;

    /// <summary>
    /// Children layout: this component sits on the player body element, next to
    /// its <see cref="PlayerRigComponent"/>, and places the camera and XR origin
    /// as children instead of moving its own element. That is the authored
    /// player tree: one element per player, body plus presentation underneath.
    ///
    /// Off keeps the older sibling layout (a floor element that follows a
    /// separate body element), so existing scenes keep working.
    /// </summary>
    public bool ChildrenFollow { get; set; }

    // TODO: remove this - only exists so the pre-tree sibling layout keeps
    // working. Once every sample and game authors a player tree, delete the
    // sibling branch in SyncFollow and the BodyElementName lookup.

    /// <summary>
    /// Child element that carries the XR origin in <see cref="ChildrenFollow"/>
    /// mode. It is placed at <c>-FloorOffset</c> under the body so tracked head
    /// and hand offsets land where they always did.
    /// </summary>
    public string XrRootName { get; set; } = "XRRig";

    /// <summary>Half-height of the capsule, used to put the floor under the body.</summary>
    public float FloorOffset { get; set; } = 0.9f;

    public bool EnableDesktop { get; set; } = true;
    public bool HideHandsOnDesktop { get; set; } = true;

    /// <summary>Right mouse captures the pointer. The host releases it (Escape, focus loss).</summary>
    public bool CaptureToggle { get; set; } = true;

    private readonly List<IWorldElement> _hands = new();

    private InputActionMap? _actions;
    private InputService? _input;
    private GameRoot? _root;
    private IWorldElement? _owner;
    private IWorldElement? _bodyElement;
    private IWorldElement? _camera;
    private IWorldElement? _xrRoot;
    private IWorldElement? _head;
    private IWorldElement? _leftHand;
    private IWorldElement? _rightHand;
    private PlayerRigComponent? _rig;

    private bool _headSeeded;
    private Vector3 _lastHeadLocal;
    private Vector3 _roomScaleCarry;
    private bool _hasXr;
    private bool _isXr;
    private bool _handsScanned;
    private bool _rigHooked;

    /// <summary>True when this rig may make its desktop camera current.</summary>
    private bool _ownsView = true;
    private bool _viewSeeded;
    private int _viewCheckTimer;

    public override string Name => "Player View Rig";
    public override string Description => "Desktop camera, XR origin and room-scale travel for a split player";

    public bool IsXr => _isXr;
    public bool HasXr => _hasXr;
    public IWorldElement? Head => _head;
    public IWorldElement? LeftHand => _leftHand;
    public IWorldElement? RightHand => _rightHand;
    public IWorldElement? BodyElement => _bodyElement;
    public IWorldElement? DesktopCamera => _camera;
    public PlayerRigComponent? Rig => _rig;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _root = GameRoot.Instance;
        _input = _root?.Registry.Get<InputService>();
        if (_root != null)
            _root.OnFixedUpdate += OnFixedUpdate;
        BindInput();
        Resolve();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_actions != null && _input != null)
            _actions.Detach(_input);

        if (_rigHooked && _rig != null)
            _rig.ResetRequested -= OnRigReset;

        if (_root != null)
            _root.OnFixedUpdate -= OnFixedUpdate;
        _root = null;

        _rigHooked = false;
        _rig = null;
        _actions = null;
        _input = null;
        _owner = null;
        _bodyElement = null;
        _camera = null;
        _head = null;
        _leftHand = null;
        _rightHand = null;
        _hands.Clear();
        _handsScanned = false;
        _ownsView = true;
        _viewSeeded = false;
        _viewCheckTimer = 0;
        base.OnDetach(worldElement);
    }

    private void OnRigReset() => _headSeeded = false;

    /// <summary>
    /// Physics steps after the world components, so re-follow here: the XR origin
    /// is synced after the tick and must use the pose that was just simulated.
    /// </summary>
    private void OnFixedUpdate(float deltaTime) => SyncFollow();

    private void BindInput()
    {
        if (_input == null)
            return;

        var actions = new InputActionMap { Name = "PlayerViewRig" };
        actions.BindButton("Capture", "mouse_right");
        actions.BindButton("Reset", InputKey.Back);
        actions.AddButton("Reset", GamepadButton.Back);
        actions.Attach(_input);
        _actions = actions;
    }

    private void Resolve()
    {
        if (_owner == null)
            return;

        if (_rig == null)
        {
            // A WorldML scene nests every root element under the parsed World
            // element; a C# scene adds roots side by side. Search the owning
            // world as well so both layouts find the named body.
            _bodyElement ??= _owner.GetComponent<PlayerRigComponent>() != null
                ? _owner
                : _owner.GetRoot().FindChildByNameRecursive(BodyElementName)
                  ?? _root?.GetWorldForElement(_owner)?.Find(BodyElementName);

            _rig = _bodyElement?.GetComponent<PlayerRigComponent>();
        }

        if (_bodyElement == null)
            _bodyElement = _rig?.Owner as IWorldElement;

        if (_rig != null && !_rigHooked)
        {
            _rigHooked = true;
            _rig.ResetRequested += OnRigReset;
        }

        if (_camera == null)
        {
            var named = _owner.FindChildByNameRecursive(DesktopCameraName)
                ?? _owner.FindChildByNameRecursive("PlayerCamera3D");
            _camera = named?.GetComponent<CameraComponent>() != null ? named : FindFirstCamera(_owner);
        }

        if (ChildrenFollow && _xrRoot == null && !string.IsNullOrWhiteSpace(XrRootName))
        {
            _xrRoot = _owner.FindChildByNameRecursive(XrRootName);
            PlaceXrOrigin();
        }

        if (_camera != null && !_viewSeeded)
        {
            _viewSeeded = true;
            RefreshViewOwnership();
        }

        if (!_handsScanned || (_hasXr && _hands.Count == 0))
        {
            _handsScanned = true;
            FindHands(_owner);
        }    }

    /// <summary>
    /// The aim ray for this player: the tracked right hand in XR, the desktop
    /// camera otherwise, and the player element's own forward if neither is
    /// available. This is the one place gameplay should ask where a player is
    /// pointing; the camera and hand elements it uses are already resolved here.
    /// </summary>
    public bool TryGetAimRay(out Vector3 origin, out Vector3 direction, out IWorldElement? source)
    {
        Resolve();

        IWorldElement? aimSource = _isXr
            ? _rightHand ?? _leftHand
            : _camera ?? (_rightHand ?? _leftHand);

        if (aimSource is null)
        {
            // A camera-less rig (headless, a test) still has a usable forward.
            aimSource = _bodyElement ?? _owner;
            if (aimSource is null)
            {
                origin = Vector3.Zero;
                direction = -Vector3.UnitZ;
                source = null;
                return false;
            }
        }

        Matrix4x4 world = aimSource.WorldTransform;
        origin = new Vector3(world.M41, world.M42, world.M43);

        var forward = new Vector3(-world.M31, -world.M32, -world.M33);
        direction = forward.LengthSquared() > 1e-8f
            ? Vector3.Normalize(forward)
            : -Vector3.UnitZ;

        source = aimSource;
        return true;
    }

    /// <summary>
    /// Places the XR origin under the body in <see cref="ChildrenFollow"/> mode.
    /// At <c>-FloorOffset</c> the tracked head keeps its authored eye height, and
    /// because the origin inherits the body's rotation it stands level with the
    /// ground instead of with world Y.
    /// </summary>
    private void PlaceXrOrigin()
    {
        if (_xrRoot is null)
            return;

        var local = _xrRoot.LocalTransform;
        _xrRoot.LocalTransform = new TRS(
            new Vector3(0f, -FloorOffset, 0f), Quaternion.Identity, local.Scale);
    }

    private static IWorldElement? FindFirstCamera(IWorldElement owner)
    {
        foreach (var child in Descendants(owner))
            if (child.GetComponent<CameraComponent>() != null)
                return child;
        return null;
    }

    private void FindHands(IWorldElement owner)
    {
        _head = null;
        _leftHand = null;
        _rightHand = null;
        _hands.Clear();

        foreach (var child in Descendants(owner))
        {
            if (child.GetComponent<XRHeadComponent>() != null)
                _head ??= child;

            if (child.GetComponent<XRHandComponent>() is { } hand)
            {
                _hands.Add(child);
                if (hand.Side == HandSide.Left)
                    _leftHand = child;
                else
                    _rightHand = child;
            }
        }
    }

    private static IEnumerable<IWorldElement> Descendants(IWorldElement root)
    {
        foreach (var child in root.Children)
        {
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }

    public override void Update(float deltaTime)
    {
        using var _zone = V12Profiler.BeginZone("Physics.PlayerViewRig.Update", V12Profiler.Colors.Physics);

        Resolve();
        _actions?.Update(deltaTime);

        // Re-evaluate view ownership a few times a second. A scene camera that
        // appears after this rig, or a game that hands the view back, should
        // not leave two current cameras (or the player locked out forever).
        if (++_viewCheckTimer >= 30)
        {
            _viewCheckTimer = 0;
            RefreshViewOwnership();
        }

        if (_rig == null || _owner == null)
            return;

        if (_actions?.GetButtonDown("Reset") == true)
            _rig.ResetToSpawn();

        // Capture only, never toggle. A toggle makes every second click release
        // the pointer again, which reads as "it takes several clicks to lock".
        // The host releases on Escape.
        if (CaptureToggle && _actions?.GetButtonDown("Capture") == true)
            GameRoot.Instance?.MouseCapture?.Capture();

        bool xrAvailable = GameRoot.Instance?.Registry.Get("XRTrackingService") != null;
        if (xrAvailable != _hasXr)
        {
            _hasXr = xrAvailable;
            _headSeeded = false;
        }

        _isXr = _hasXr || _rig.IsXr;
        SetHandVisuals();
        ApplyCamera();

        if (_isXr)
        {
            using (V12Profiler.BeginZone("Physics.PlayerViewRig.RoomScale", V12Profiler.Colors.Physics))
                ApplyRoomScaleOffset();
            _rig.SetMovementYaw(HeadYaw());
        }
        else
        {
            _rig.SetMovementYaw(null);
        }

        SyncFollow();
    }

    /// <summary>
    /// Follows the body with the floor rig. Also runs after the physics step, so
    /// the XR origin (and every hand under it) matches the pose that was just
    /// simulated instead of trailing it by a frame.
    /// </summary>
    private void SyncFollow()
    {
        if (_rig == null || _owner == null)
            return;

        // Children layout: the body element is the player, and the camera/XR
        // origin are its children, so their poses are already relative to it.
        // The XR origin is the exception: room-scale physical travel must not
        // be applied twice (once through the body's tracked offset and again
        // by the tracked room offset), so keep the play-space origin recentred
        // horizontally under the head, directly above the body. This is the
        // tree-layout counterpart of the headOffset subtraction below.
        if (ChildrenFollow)
        {
            if (_xrRoot is not null)
            {
                Vector3 headLocal = _isXr && _head is not null
                    ? _head.LocalTransform.Position
                    : Vector3.Zero;
                TRS xrLocal = _xrRoot.LocalTransform;
                _xrRoot.LocalTransform = new TRS(
                    new Vector3(-headLocal.X, -FloorOffset, -headLocal.Z),
                    xrLocal.Rotation, xrLocal.Scale);
            }
            return;
        }

        using var _zone = V12Profiler.BeginZone("Physics.PlayerViewRig.SyncFollow", V12Profiler.Colors.Physics);

        // The physics system writes the body element from the post-step pose, so
        // it is fresher than the rig's pre-step read.
        var bodyPosition = _bodyElement?.LocalTransform.Position ?? _rig.Body.Position;

        // A seated body carries the carrier's full orientation (a car's pitch and
        // roll); a standing body is upright and only yaw turns it. XR is always
        // yaw-only: the origin copies this rotation every frame, so any roll or
        // pitch picked up by the physics capsule rolls the entire world (and the
        // headset view) sideways.
        var rotation = !_isXr && _rig.Body.HasOrientation
            ? _rig.Body.Orientation
            : Quaternion.CreateFromYawPitchRoll(_rig.Body.Yaw, 0f, 0f);

        var headOffset = _isXr && _head != null
            ? Vector3.Transform(_head.LocalTransform.Position, rotation)
            : Vector3.Zero;

        // "Below the body" is the body's own down, not world -Y: on a planet the
        // floor sits toward the centre, so a world-Y offset would put the camera
        // beside the player instead of under it. A planar rig's down is -Y, so
        // this is unchanged there.
        var down = Vector3.Transform(-Vector3.UnitY, rotation);

        var rigPosition = bodyPosition + down * FloorOffset - headOffset;

        TRS local = _owner.LocalTransform;
        _owner.LocalTransform = new TRS(rigPosition, rotation, local.Scale);
    }

    /// <summary>Horizontal yaw of the tracked head, used as the movement basis.</summary>
    private float? HeadYaw()
    {
        if (_head == null)
            return null;

        Matrix4x4 m = _head.WorldTransform;
        var forward = new Vector3(-m.M31, 0f, -m.M33);
        if (forward.LengthSquared() < 1e-6f)
            return null;

        return MathF.Atan2(-forward.X, -forward.Z);
    }

    private void SetHandVisuals()
    {
        bool visible = _isXr || !HideHandsOnDesktop;
        foreach (var hand in _hands)
            hand.Active = visible;
    }

    /// <summary>
    /// Decides whether the desktop camera may be current. Ownership is "nobody
    /// else is current"; a scene or spectator camera wins, and the player takes
    /// the view back once that camera stops being current.
    /// </summary>
    private void RefreshViewOwnership()
    {
        _ownsView = _camera is null || !CameraOwnership.HasOtherCurrent(_camera, _camera);
    }

    private void ApplyCamera()
    {
        if (_camera == null)
            return;

        if (_camera.GetComponent<CameraComponent>() is { } camera)
            camera.IsCurrent = !_isXr && _ownsView;

        if (_isXr || !EnableDesktop)
            return;

        _camera.LocalTransform = new TRS(
            new Vector3(0f, ChildrenFollow ? EyeHeight - FloorOffset : EyeHeight, 0f),
            Quaternion.CreateFromYawPitchRoll(0f, _rig!.ViewPitch, 0f),
            Vector3.One);
    }

    /// <summary>
    /// Physical walking: the tracked head travel in room space becomes a body
    /// offset this tick. The delta is rotated by the rig yaw so forward stays
    /// forward after a turn.
    /// </summary>
    private void ApplyRoomScaleOffset()
    {
        if (_head == null || _rig == null)
        {
            _headSeeded = false;
            _roomScaleCarry = Vector3.Zero;
            return;
        }

        var headLocal = _head.LocalTransform.Position;
        if (!_headSeeded)
        {
            _headSeeded = true;
            _lastHeadLocal = headLocal;
            _roomScaleCarry = Vector3.Zero;
            return;
        }

        var localDelta = new Vector3(
            headLocal.X - _lastHeadLocal.X,
            0f,
            headLocal.Z - _lastHeadLocal.Z);
        _lastHeadLocal = headLocal;

        // Carry sub-threshold movement instead of dropping it. Discarding each
        // small frame delta put a hard speed floor on room-scale walking: lean
        // slowly and the body never moved until the per-tick delta cleared the
        // threshold. Accumulating keeps tracking jitter out while making slow
        // movement work.
        _roomScaleCarry += localDelta;

        if (_roomScaleCarry.LengthSquared() < 1e-6f)
            return;

        var delta = _roomScaleCarry;
        _roomScaleCarry = Vector3.Zero;

        // Tracked travel is in the rig's own frame. In children mode the body
        // carries the full surface orientation, so use it; the sibling layout is
        // a floor rig and only turns in yaw.
        Quaternion rotation;
        if (ChildrenFollow && _bodyElement != null
            && Matrix4x4.Decompose(_bodyElement.WorldTransform, out _, out var bodyRotation, out _))
        {
            rotation = bodyRotation;
        }
        else
        {
            rotation = Quaternion.CreateFromYawPitchRoll(_rig.Body.Yaw, 0f, 0f);
        }

        _rig.AddTrackedOffset(Vector3.Transform(delta, rotation));
    }

    public override IWorldElement BuildUI() => new Element();
}
