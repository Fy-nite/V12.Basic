using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Launcher;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Diagnostics;
using V12.Core.Input;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Grabbing
{
    /// <summary>
    /// Reusable desktop and XR grabber. Attach it to the player element, give the
    /// props a <see cref="GrabbableComponent"/> and a dynamic
    /// <see cref="PhysicsBodyComponent"/>, and it handles aim, hold, throw and the
    /// physics coupling. Desktop uses the current camera and the <c>interact</c>
    /// action plus left mouse; XR uses the tracked hands and the trigger or grip
    /// axes published by the host as <c>xr_&lt;side&gt;_trigger</c> and
    /// <c>xr_&lt;side&gt;_grip</c>.
    ///
    /// The held body stays dynamic. Each fixed tick its velocity is driven toward
    /// the hand or aim point, so it still collides with the world and can push
    /// other bodies instead of ghosting through them.
    /// </summary>
    [ComponentEntry("GAMEPLAY", "Grabber", SortOrder = 13, Icon = "hand-back-fist", SingleInstance = true)]
    public sealed class GrabberComponent : ComponentBase
    {
        private const int DesktopHand = 0;
        private const int LeftHand = 1;
        private const int RightHand = 2;

        // ── Tuning ──────────────────────────────────────────────────────────

        /// <summary>Desktop ray length in world units.</summary>
        public float Reach { get; set; } = 4.5f;

        /// <summary>XR ray length in world units.</summary>
        public float XrReach { get; set; } = 3f;

        /// <summary>Desktop hold distance when the hit is closer than this.</summary>
        public float HoldDistance { get; set; } = 2.2f;

        /// <summary>How hard the held body is pulled toward its target.</summary>
        public float FollowSharpness { get; set; } = 18f;

        /// <summary>Upper bound on the held body's speed before the mass falloff.</summary>
        public float MaxFollowSpeed { get; set; } = 18f;

        /// <summary>How much heavier bodies lag. 0 = mass ignored, 0.5 = speed
        /// scales with the square root of mass.</summary>
        public float MassSpeedFalloff { get; set; } = 0.35f;

        /// <summary>How hard a held body is rotated toward the hand or aim.</summary>
        public float RotationSharpness { get; set; } = 14f;

        /// <summary>Upper bound on angular speed while held, radians per second.</summary>
        public float MaxAngularSpeed { get; set; } = 14f;

        /// <summary>Scale applied to the release velocity.</summary>
        public float ThrowMultiplier { get; set; } = 1.15f;

        /// <summary>Release velocity is clamped to this length.</summary>
        public float MaxThrowSpeed { get; set; } = 18f;

        /// <summary>Release a held body once it is this far from its target for
        /// longer than <see cref="BreakDelay"/>.</summary>
        public float BreakDistance { get; set; } = 3.5f;

        /// <summary>Seconds a held body may be beyond the break distance.</summary>
        public float BreakDelay { get; set; } = 0.6f;

        /// <summary>Only dynamic bodies carrying a <see cref="GrabbableComponent"/>
        /// can be grabbed. Turn off for a sandbox that grabs every dynamic body.</summary>
        public bool RequireGrabbable { get; set; } = true;

        /// <summary>Use the XR grip axis as a second grab input.</summary>
        public bool UseGrip { get; set; } = true;

        public float TriggerThreshold { get; set; } = 0.55f;
        public float ReleaseThreshold { get; set; } = 0.3f;

        /// <summary>
        /// Seconds the trigger may read released before a held body is dropped.
        /// A host that publishes XR axes once per rendered frame can leave one
        /// fixed step reading zero while the trigger is still held; without this
        /// window the grab releases itself and re-grabs on the next step, which
        /// looks like the box flashing in your hand.
        /// </summary>
        public float ReleaseGraceTime { get; set; } = 0.05f;

        /// <summary>
        /// Seconds a lost aim is remembered before it is cleared. A single
        /// missed raycast (a body at rest, a step where the ray grazes an edge)
        /// should not blink the hover highlight on and off; a real look-away
        /// still clears within this window.
        /// </summary>
        public float AimGraceTime { get; set; } = 0.08f;

        public bool EnableDesktop { get; set; } = true;
        public bool EnableXr { get; set; } = true;

        // Runtime-only: the player's own body when it lives on a separate
        // element. Kept out of the component property bag so a snapshot or save
        // never tries to serialize a live body reference.
        private PhysicsBodyComponent? _playerBody;

        /// <summary>
        /// Set when a controller keeps the player body on a separate element.
        /// The grabber uses it to skip the self-hit when the camera sits inside
        /// the capsule; otherwise it falls back to a body on its own element.
        /// </summary>
        public void SetPlayerBody(PhysicsBodyComponent? body) => _playerBody = body;

        // ── Runtime ─────────────────────────────────────────────────────────

        private sealed class HeldState
        {
            public required IPhysicsBody Body;
            public required IWorldElement Element;
            public required GrabbableComponent Grabbable;
            public required int Hand;
            public required float HoldDistance;
            public required Vector3 LocalOffset;
            public required Quaternion LocalRotation;
            public required float SavedGravityScale;
            public required bool SavedLockRotation;
            public required bool SnapRotation;
            public Vector3 PreviousTarget;
            public Vector3 TargetVelocity;
            public float StuckTime;
            public float ReleaseTime;
            public bool HasPreviousTarget;
        }

        private readonly HeldState?[] _held = new HeldState?[3];

        private InputActionMap? _actions;
        private InputService? _input;
        private IPhysicsBackend? _physics;
        private GameRoot? _root;
        private IWorldElement? _owner;
        private IWorldElement? _desktopCamera;
        private IWorldElement? _leftHand;
        private IWorldElement? _rightHand;
        private LaserComponent? _laser;

        private bool _hasXr;
        private bool _desktopReady;
        private float _rigScanTimer;
        private GrabbableComponent? _aimed;
        private float _aimGraceRemaining;
        private readonly float[] _lastHandTrigger = new float[3];
        private float _lastPadGrabAxis;

        public override string Name => "Grabber";
        public override string Description => "Desktop and XR physics grabber";

        /// <summary>The grabbable currently under the desktop ray or either XR hand.</summary>
        public GrabbableComponent? Aimed => _aimed;

        public bool IsAiming => _aimed != null;
        public bool IsHolding => HeldCount > 0;
        public int HeldCount
        {
            get
            {
                int count = 0;
                foreach (var state in _held)
                    if (state != null) count++;
                return count;
            }
        }

        /// <summary>Element held by the desktop grab or the first occupied hand.</summary>
        public IWorldElement? HeldElement
        {
            get
            {
                foreach (var state in _held)
                    if (state != null) return state.Element;
                return null;
            }
        }

        public GrabbableComponent? HeldGrabbable
        {
            get
            {
                foreach (var state in _held)
                    if (state != null) return state.Grabbable;
                return null;
            }
        }

        /// <summary>
        /// What the active hand is aiming at, using the shared laser when it is
        /// present. Useful for HUDs and tests; grabbing still goes through Update.
        /// </summary>
        public bool TryGetAimedGrabbable(out GrabbableComponent? grabbable)
        {
            grabbable = null;
            if (_owner == null)
                return false;

            ResolveRig(force: false);

            if (_hasXr)
            {
                if (_rightHand == null)
                    return false;

                var (origin, direction, _) = HandAim(_rightHand);
                var hit = GetHit(RightHand, _rightHand, origin, direction, XrReach, out bool didHit);
                if (!didHit)
                    return false;

                grabbable = hit.Grabbable;
                return grabbable != null;
            }

            var (desktopOrigin, desktopDirection, _) = CameraAim();
            var desktopHit = GetHit(DesktopHand, null, desktopOrigin, desktopDirection, Reach, out bool desktopDidHit);
            if (!desktopDidHit)
                return false;

            grabbable = desktopHit.Grabbable;
            return grabbable != null;
        }

        public event Action<GrabberComponent, GrabbableComponent>? AimChanged;
        public event Action<GrabberComponent, GrabbableComponent>? Grabbed;
        public event Action<GrabberComponent, GrabbableComponent>? Released;

        // ── Lifecycle ───────────────────────────────────────────────────────

        public override void OnAttach(IWorldElement worldElement)
        {
            base.OnAttach(worldElement);
            _owner = worldElement;
            _root = GameRoot.Instance;
            _physics = _root?.PhysicsBackend;
            _input = _root?.Registry.Get<InputService>();
            BindInput();
            ResolveRig(force: true);
        }

        public override void OnDetach(IWorldElement worldElement)
        {
            ReleaseAll(throwHeld: false);
            if (_actions != null && _input != null)
                _actions.Detach(_input);
            _actions = null;
            _input = null;
            _physics = null;
            _owner = null;
            _desktopCamera = null;
            _leftHand = null;
            _rightHand = null;
            _laser = null;
            base.OnDetach(worldElement);
        }

        private void BindInput()
        {
            if (_input == null)
            {
                GameRoot.Log?.Warning("[Grabber] No InputService; grab input disabled.");
                return;
            }

            var actions = new InputActionMap { Name = "Grabber" };

            // Desktop. interact is R on the keyboard and X on a pad; the left
            // mouse is the same action for players who expect to click props.
            // Keep the mouse source separate so a gamepad can grab while the
            // pointer is free (a phone or a controller-only session).
            actions.BindButton("MouseGrab", "mouse_left");
            actions.BindButton("PadGrab", "interact");
            actions.AddButton("PadGrab", GamepadButton.X);
            actions.AddButton("PadGrab", GamepadButton.RightStick);
            actions.BindAxis("PadGrabAxis", GamepadAxis.TriggerRight);

            // XR hands. The click edges are the authoritative grab state: an
            // analog trigger value is host-frame data and may be cleared between
            // fixed steps, while a held click stays latched in the action map.
            actions.BindAxis("LeftTrigger", "xr_left_trigger", "");
            actions.BindAxis("RightTrigger", "xr_right_trigger", "");
            actions.BindAxis("LeftGrip", "xr_left_grip", "");
            actions.BindAxis("RightGrip", "xr_right_grip", "");
            actions.BindButton("LeftTriggerClick", "xr_left_trigger_click");
            actions.BindButton("RightTriggerClick", "xr_right_trigger_click");
            actions.BindButton("LeftGripClick", "xr_left_grip_click");
            actions.BindButton("RightGripClick", "xr_right_grip_click");

            actions.Attach(_input);
            _actions = actions;
        }

        // ── Tick ────────────────────────────────────────────────────────────

        public override void Update(float deltaTime)
        {
            if (_actions == null)
                return;

            using var _zone = V12Profiler.BeginZone("Physics.Grabber.Update", V12Profiler.Colors.Physics);

            _actions.Update(deltaTime);
            _physics ??= _root?.PhysicsBackend;

            // Split-rig players name the capsule PlayerBody. Resolve it lazily so
            // attach order (motor before body parse) cannot leave the self-body
            // null and make the grab ray stop on the player's own capsule.
            if (_playerBody == null && _owner != null)
                _playerBody = _owner.GetRoot()
                    .FindChildByNameRecursive("PlayerBody")
                    ?.GetComponent<PhysicsBodyComponent>();

            bool xr = _root?.Registry.Get("XRTrackingService") != null;
            if (xr != _hasXr)
            {
                ReleaseAll(throwHeld: false);
                _hasXr = xr;
                ResolveRig(force: true);
            }

            _rigScanTimer -= deltaTime;
            if (_rigScanTimer <= 0f)
            {
                _rigScanTimer = 0.5f;
                ResolveRig(force: false);
            }

            using (V12Profiler.BeginZone("Physics.Grabber.Aim", V12Profiler.Colors.Physics))
            {
                if (_hasXr && EnableXr)
                    UpdateXr(deltaTime);
                else if (!_hasXr && EnableDesktop)
                    UpdateDesktop(deltaTime);
            }

            using (V12Profiler.BeginZone("Physics.Grabber.Held", V12Profiler.Colors.Physics))
                UpdateHeld(deltaTime);
        }

        private void UpdateDesktop(float deltaTime)
        {
            if (_owner == null || _desktopCamera == null || _physics == null)
                return;

            float padGrabAxis = _actions!.GetAxis("PadGrabAxis");
            bool padHeld = _actions.GetButton("PadGrab") ||
                           padGrabAxis > TriggerThreshold;
            bool padPressed = _actions.GetButtonDown("PadGrab") ||
                              (padGrabAxis > TriggerThreshold && _lastPadGrabAxis <= TriggerThreshold);
            _lastPadGrabAxis = padGrabAxis;

            // With the pointer free, a click is for focusing or locking the
            // window, not for grabbing. Without this, clicking to capture the
            // mouse also picks up whatever prop is under the crosshair. A pad
            // grab is not a pointer click, so it still works on a phone.
            if (_root?.MouseCapture is { IsCaptured: false } && !padHeld && !padPressed)
            {
                if (_held[DesktopHand] != null)
                    Release(DesktopHand, throwHeld: false);
                _desktopReady = true;
                UpdateAim(null, deltaTime);
                return;
            }

            var (origin, direction, rotation) = CameraAim();
            var hit = GetHit(DesktopHand, null, origin, direction, Reach, out bool didHit);

            UpdateAim(didHit ? hit.Grabbable : null, deltaTime);

            bool held = _held[DesktopHand] != null;
            bool mouseHeld = _actions.GetButton("MouseGrab");
            bool mousePressed = _actions.GetButtonDown("MouseGrab");
            bool pressed = mouseHeld || padHeld;
            bool pressedEdge = mousePressed || padPressed;

            if (held)
            {
                if (!pressed)
                    Release(DesktopHand, throwHeld: true);
                return;
            }

            if (!pressed && !pressedEdge)
            {
                // Re-arm on release. This is what stops a held button from
                // immediately grabbing the next prop after a release or break.
                _desktopReady = true;
                return;
            }

            // Edge-trigger so holding the button after a release does not
            // immediately grab the next prop under the crosshair.
            if (!_desktopReady)
                return;

            if (!didHit || hit.Grabbable == null)
                return;

            // A click that went down and back up between two fixed steps has no
            // held state left by the time this runs; the latched edge is what
            // makes it count. The next step sees the release and drops it.
            TryGrab(DesktopHand, hit, origin, direction, rotation);
            _desktopReady = false;
        }

        private void UpdateXr(float deltaTime)
        {
            if (_physics == null)
                return;

            GrabbableComponent? bestAim = null;
            float bestDistance = float.MaxValue;

            UpdateHand(LeftHand, _leftHand, "LeftTrigger", "LeftGrip",
                "LeftTriggerClick", "LeftGripClick", deltaTime, ref bestAim, ref bestDistance);
            UpdateHand(RightHand, _rightHand, "RightTrigger", "RightGrip",
                "RightTriggerClick", "RightGripClick", deltaTime, ref bestAim, ref bestDistance);

            UpdateAim(bestAim, deltaTime);
        }

        private void UpdateHand(
            int hand, IWorldElement? handElement,
            string triggerAction, string gripAction,
            string triggerClickAction, string gripClickAction,
            float deltaTime,
            ref GrabbableComponent? bestAim, ref float bestDistance)
        {
            if (handElement == null || _actions == null)
                return;

            // The click edge is the authoritative grab press. A trigger that is
            // pressed and released between two fixed steps leaves no held state
            // for the next step, so a purely level read would swallow the tap.
            float analogTrigger = _actions.GetAxis(triggerAction);
            float analogGrip = UseGrip ? _actions.GetAxis(gripAction) : 0f;
            bool clickHeld = _actions.GetButton(triggerClickAction)
                || (UseGrip && _actions.GetButton(gripClickAction));
            bool clickPressed = _actions.GetButtonDown(triggerClickAction)
                || (UseGrip && _actions.GetButtonDown(gripClickAction));
            float analog = MathF.Max(analogTrigger, analogGrip);

            float previousAnalog = _lastHandTrigger[hand];
            _lastHandTrigger[hand] = analog;

            bool analogHeld = analog >= TriggerThreshold;
            bool analogPressed = analogHeld && previousAnalog < TriggerThreshold;

            bool held = _held[hand] != null;
            bool pressed = clickHeld || analogHeld;
            bool pressedEdge = clickPressed || analogPressed;
            bool released = !clickHeld && analog <= ReleaseThreshold;

            // Resolve the aim even while the trigger is up: the shared laser and
            // the sample's hover highlight read Aimed, and pointing at a prop
            // should show it before the player commits to a grab.
            if (!held)
            {
                var (origin, direction, rotation) = HandAim(handElement);
                var hit = GetHit(hand, handElement, origin, direction, XrReach, out bool didHit);
                if (didHit && hit.Grabbable != null && hit.Distance < bestDistance)
                {
                    bestDistance = hit.Distance;
                    bestAim = hit.Grabbable;
                }

                if ((pressed || pressedEdge) && didHit && hit.Grabbable != null)
                    TryGrab(hand, hit, origin, direction, rotation);
                return;
            }

            if (released)
            {
                var state = _held[hand]!;
                state.ReleaseTime += MathF.Max(0f, deltaTime);
                if (state.ReleaseTime >= ReleaseGraceTime)
                    Release(hand, throwHeld: true);
            }
            else if (_held[hand] is { } state)
            {
                state.ReleaseTime = 0f;
            }
        }

        private void UpdateAim(GrabbableComponent? aimed, float deltaTime)
        {
            if (aimed != null)
            {
                _aimGraceRemaining = AimGraceTime;
                if (ReferenceEquals(_aimed, aimed))
                    return;

                _aimed = aimed;
                try { AimChanged?.Invoke(this, aimed); } catch { }
                return;
            }

            if (_aimed == null)
                return;

            // Remember the last aim for a moment so a single missed cast cannot
            // blink the highlight (and the HUD prompt) on and off.
            if (_aimGraceRemaining > 0f)
            {
                _aimGraceRemaining -= MathF.Max(0f, deltaTime);
                if (_aimGraceRemaining > 0f)
                    return;
            }

            _aimed = null;
            try { AimChanged?.Invoke(this, null!); } catch { }
        }

        // ── Grab / release ──────────────────────────────────────────────────

        private readonly struct Hit
        {
            public required IPhysicsBody Body { get; init; }
            public required IWorldElement Element { get; init; }
            public required GrabbableComponent? Grabbable { get; init; }
            public required Vector3 Point { get; init; }
            public required float Distance { get; init; }
        }

        private Hit Cast(Vector3 origin, Vector3 direction, float reach, out bool didHit)
        {
            didHit = false;
            if (_physics == null)
                return default;

            using var _zone = V12Profiler.BeginZone("Physics.Grabber.Cast", V12Profiler.Colors.Physics);

            var playerBody = _playerBody?.Body ?? _owner?.GetComponent<PhysicsBodyComponent>()?.Body;
            var start = origin;

            // The desktop camera sits inside the player capsule. A ray from the
            // eye hits the player's own body first, so step past it and re-cast.
            // XR rays start at the hand and normally take the first path.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var ray = new Ray { Origin = start, Direction = direction, MaxDistance = reach };
                // Exclude the player's own capsule, which contains the camera and
                // would otherwise be the first hit every time.
                if (!_physics.Raycast(ray, playerBody, out var hit) || hit.Body == null)
                    return default;

                if (playerBody != null && ReferenceEquals(hit.Body, playerBody))
                {
                    start += direction * 0.6f;
                    continue;
                }

                var element = FindElementForBody(hit.Body);
                if (element == null)
                    return default;

                var grabbable = element.GetComponent<GrabbableComponent>();
                if (RequireGrabbable && grabbable == null)
                    return default;
                if (grabbable is { CanGrab: false })
                    return default;
                var socketable = element.GetComponent<SocketableComponent>();
                if (!hit.Body.IsDynamic && socketable?.Socket == null)
                    return default;

                didHit = true;
                return new Hit
                {
                    Body = hit.Body,
                    Element = element,
                    Grabbable = grabbable,
                    Point = hit.Point,
                    Distance = hit.Distance + Vector3.Distance(origin, start),
                };
            }

            return default;
        }

        /// <summary>
        /// Resolve the aim for one hand. A matching LaserComponent is
        /// authoritative: if it is present, the grabber never casts its own ray.
        /// </summary>
        private Hit GetHit(
            int hand,
            IWorldElement? handElement,
            Vector3 origin,
            Vector3 direction,
            float reach,
            out bool didHit)
        {
            didHit = false;

            if (TryGetLaserHit(hand, handElement, out var laserHit))
            {
                if (!laserHit.HasHit || laserHit.Body == null || laserHit.Element == null)
                    return default;

                var grabbable = laserHit.Element.GetComponent<GrabbableComponent>();
                if (RequireGrabbable && grabbable == null)
                    return default;
                if (grabbable is { CanGrab: false })
                    return default;
                var socketable = laserHit.Element.GetComponent<SocketableComponent>();
                if (!laserHit.Body.IsDynamic && socketable?.Socket == null)
                    return default;

                didHit = true;
                return new Hit
                {
                    Body = laserHit.Body,
                    Element = laserHit.Element,
                    Grabbable = grabbable,
                    Point = laserHit.Point,
                    Distance = laserHit.Distance,
                };
            }

            return Cast(origin, direction, reach, out didHit);
        }

        private bool TryGetLaserHit(int hand, IWorldElement? handElement, out ToolHit hit)
        {
            hit = default;

            if (_laser == null || !_laser.Enabled)
                return false;

            if (_hasXr)
            {
                bool onThisHand = handElement != null && IsSameOrDescendant(_laser.Owner, handElement);
                bool onAnyHand = IsHandOrDescendant(_laser.Owner);
                bool playerLevel = !onAnyHand;

                if (!onThisHand && !(playerLevel && hand == RightHand))
                    return false;
            }
            else if (hand != DesktopHand)
            {
                return false;
            }

            hit = _laser.Hit;
            return true;
        }

        private static bool IsSameOrDescendant(IWorldElement? candidate, IWorldElement ancestor)
        {
            for (var current = candidate; current != null; current = current.Parent)
                if (ReferenceEquals(current, ancestor))
                    return true;

            return false;
        }

        private static bool IsHandOrDescendant(IWorldElement? element)
        {
            for (var current = element; current != null; current = current.Parent)
                if (current.GetComponent<XRHandComponent>() != null)
                    return true;

            return false;
        }

        private void TryGrab(int hand, in Hit hit, Vector3 origin, Vector3 direction, Quaternion aimRotation)
        {
            // A socketed item is suspended (kinematic, no gravity) so it can rest
            // in place and still be aimed at. Grabbing pulls it out first: eject
            // from the socket without restoring its old pose, then take over the
            // now-live body from where it sits.
            var element = hit.Element;
            var body = hit.Body;
            var socket = element.GetComponent<SocketableComponent>()?.Socket;
            if (socket != null)
            {
                socket.TryEject(restoreTransform: false);
                body = element.GetComponent<PhysicsBodyComponent>()?.Body ?? body;
            }

            // One body, one hand. A second hand grabbing the same body would
            // fight the first for the same body velocity.
            for (int i = 0; i < _held.Length; i++)
                if (_held[i]?.Body == body)
                    Release(i, throwHeld: false);

            var grabbable = hit.Grabbable ?? new GrabbableComponent();
            float hold = grabbable.HoldDistance > 0f
                ? grabbable.HoldDistance
                : hand == DesktopHand ? HoldDistance : hit.Distance;

            if (hand == DesktopHand)
                hold = MathF.Max(hold, MathF.Min(hit.Distance, Reach));
            else
                hold = hit.Distance;

            var holdPoint = origin + direction * hold;
            var bodyPosition = body.Position;
            var offset = bodyPosition - holdPoint;
            var localOffset = Vector3.Transform(offset, Quaternion.Conjugate(aimRotation));

            // Hold the object's world orientation in the aim frame, not the aim's
            // orientation inside the object. The target is aim * LocalRotation, so
            // this has to be aimInverse * body: a grab at a corner must not impart
            // the grab-time aim rotation, or turning your head spins the object
            // about the grabbed point (a 180 turn flips its face backwards).
            var localRotation = Quaternion.Conjugate(aimRotation) * body.Rotation;

            var state = new HeldState
            {
                Body = body,
                Element = element,
                Grabbable = grabbable,
                Hand = hand,
                HoldDistance = hold,
                LocalOffset = localOffset,
                LocalRotation = localRotation,
                SavedGravityScale = body.GravityScale,
                SavedLockRotation = body.LockRotation,
                SnapRotation = grabbable.RotateWithHand && !grabbable.LockRotation,
                PreviousTarget = bodyPosition,
            };

            // The body stays dynamic. Gravity is disabled only while held so it
            // floats in the hand; collisions and response stay live.
            body.GravityScale = 0f;
            body.LockRotation = grabbable.LockRotation;
            body.LinearVelocity = Vector3.Zero;
            body.AngularVelocity = Vector3.Zero;

            _held[hand] = state;

            // A replicated element is not ours to simulate yet. Ask the host; the
            // grant flips it to a locally simulated body and the grab keeps
            // working from there.
            SimulationAuthority.Claim(GameRoot.Instance, element);

            if (grabbable.Owner != null)
                grabbable.NotifyGrabbed(this, element);
            try { Grabbed?.Invoke(this, grabbable); } catch { }
        }

        /// <summary>
        /// Keep the held state pointing at the body the component currently owns.
        /// A grant from the host replaces the follower with a dynamic body.
        /// </summary>
        private static void ResyncHeldBody(HeldState state)
        {
            var live = state.Element?.GetComponent<PhysicsBodyComponent>()?.Body;
            if (live is null || ReferenceEquals(live, state.Body)) return;

            live.GravityScale = 0f;
            live.LockRotation = state.SavedLockRotation;
            live.LinearVelocity = Vector3.Zero;
            state.Body = live;
        }

        private void UpdateHeld(float deltaTime)
        {
            if (_physics == null || _owner == null)
                return;

            float dt = MathF.Max(deltaTime, 1e-4f);

            for (int hand = 0; hand < _held.Length; hand++)
            {
                var state = _held[hand];
                if (state == null)
                    continue;

                // The backend body is rebuilt when the host grants authority (the
                // element flips from follower to simulated), so follow the live
                // body instead of writing through a destroyed handle.
                ResyncHeldBody(state);

                if (state.Body.IsCharacterController)
                {
                    Release(hand, throwHeld: false);
                    continue;
                }

                if (!TryGetTarget(state, out var targetPosition, out var targetRotation))
                {
                    Release(hand, throwHeld: false);
                    continue;
                }

                if (!state.HasPreviousTarget)
                {
                    state.PreviousTarget = targetPosition;
                    state.HasPreviousTarget = true;
                }

                state.TargetVelocity = (targetPosition - state.PreviousTarget) / dt;
                state.PreviousTarget = targetPosition;

                var error = targetPosition - state.Body.Position;
                float massFalloff = MathF.Pow(MathF.Max(1f, state.Body.Mass), MassSpeedFalloff);
                float speedLimit = MathF.Max(1f, MaxFollowSpeed / massFalloff);
                var desired = error * FollowSharpness;
                if (desired.LengthSquared() > speedLimit * speedLimit)
                    desired = Vector3.Normalize(desired) * speedLimit;
                if (error.LengthSquared() < 0.0004f)
                    desired = Vector3.Zero;

                state.Body.LinearVelocity = desired;

                if (state.SnapRotation)
                {
                    var rotationError = targetRotation * Quaternion.Conjugate(state.Body.Rotation);
                    if (rotationError.W < 0f)
                        rotationError = Quaternion.Negate(rotationError);

                    float angle = 2f * MathF.Acos(Math.Clamp(rotationError.W, -1f, 1f));
                    if (angle > 0.0005f)
                    {
                        float sinHalf = MathF.Sqrt(MathF.Max(0f, 1f - rotationError.W * rotationError.W));
                        var axis = sinHalf > 1e-5f
                            ? new Vector3(rotationError.X, rotationError.Y, rotationError.Z) / sinHalf
                            : Vector3.Zero;
                        float speed = MathF.Min(angle * RotationSharpness, MaxAngularSpeed);
                        state.Body.AngularVelocity = axis * speed;
                    }
                    else
                    {
                        state.Body.AngularVelocity = Vector3.Zero;
                    }
                }
                else
                {
                    state.Body.AngularVelocity = Vector3.Zero;
                }

                if (error.LengthSquared() > BreakDistance * BreakDistance)
                {
                    state.StuckTime += dt;
                    if (state.StuckTime >= BreakDelay)
                        Release(hand, throwHeld: false);
                }
                else
                {
                    state.StuckTime = 0f;
                }
            }
        }

        private bool TryGetTarget(HeldState state, out Vector3 position, out Quaternion rotation)
        {
            position = state.Body.Position;
            rotation = state.Body.Rotation;

            switch (state.Hand)
            {
                case DesktopHand:
                    if (_desktopCamera == null)
                        return false;
                    var (origin, direction, aimRotation) = CameraAim();
                    var holdPoint = origin + direction * state.HoldDistance;
                    position = holdPoint + Vector3.Transform(state.LocalOffset, aimRotation);
                    rotation = aimRotation * state.LocalRotation;
                    return true;

                case LeftHand:
                    if (_leftHand == null)
                        return false;
                    return HandTarget(_leftHand, state, out position, out rotation);

                case RightHand:
                    if (_rightHand == null)
                        return false;
                    return HandTarget(_rightHand, state, out position, out rotation);
            }

            return false;
        }

        private static bool HandTarget(
            IWorldElement hand, HeldState state, out Vector3 position, out Quaternion rotation)
        {
            var (handPosition, _, handRotation) = PoseOf(hand.WorldTransform);
            position = handPosition + Vector3.Transform(state.LocalOffset, handRotation);
            rotation = handRotation * state.LocalRotation;
            return true;
        }

        private void Release(int hand, bool throwHeld)
        {
            var state = _held[hand];
            if (state == null)
                return;

            _held[hand] = null;

            var body = state.Body;
            body.GravityScale = state.SavedGravityScale;
            body.LockRotation = state.SavedLockRotation;

            // Hand the element back to the host so it resumes simulation.
            SimulationAuthority.Release(GameRoot.Instance, state.Element);

            if (throwHeld)
            {
                var velocity = state.TargetVelocity * state.Grabbable.ThrowMultiplier * ThrowMultiplier;
                if (velocity.LengthSquared() > MaxThrowSpeed * MaxThrowSpeed)
                    velocity = Vector3.Normalize(velocity) * MaxThrowSpeed;
                body.LinearVelocity = velocity;
            }

            if (state.Grabbable.Owner != null)
                state.Grabbable.NotifyReleased(this, state.Element);
            try { Released?.Invoke(this, state.Grabbable); } catch { }

            if (hand == DesktopHand)
                _desktopReady = false;
        }

        /// <summary>Release every held body. Used on a reset or when the player
        /// switches between desktop and XR.</summary>
        public void ReleaseAll(bool throwHeld = false)
        {
            for (int hand = 0; hand < _held.Length; hand++)
                Release(hand, throwHeld);
            _desktopReady = true;
        }

        // ── Rig / aim helpers ───────────────────────────────────────────────

        private void ResolveRig(bool force)
        {
            if (_owner == null)
                return;

            if (force || _desktopCamera == null)
                _desktopCamera = FindCamera(_owner);

            if (force || _laser == null)
            {
                _laser = _owner.GetComponent<LaserComponent>()
                    ?? _owner.FindChildByNameRecursive("Laser")?.GetComponent<LaserComponent>();
            }

            if (force || _leftHand == null || _rightHand == null)
            {
                FindHands(_owner);
                if (force)
                    _desktopReady = true;
            }
        }

        private static IWorldElement? FindCamera(IWorldElement owner)
        {
            var named = owner.FindChildByNameRecursive("DesktopCamera")
                ?? owner.FindChildByNameRecursive("PlayerCamera3D");
            if (named != null && named.GetComponent<CameraComponent>() != null)
                return named;

            foreach (var child in Descendants(owner))
                if (child.GetComponent<CameraComponent>() != null)
                    return child;

            return null;
        }

        private void FindHands(IWorldElement owner)
        {
            _leftHand = null;
            _rightHand = null;

            foreach (var child in Descendants(owner))
            {
                if (child.GetComponent<XRHandComponent>() is not { } hand)
                    continue;
                if (hand.Side == HandSide.Left) _leftHand = child;
                else _rightHand = child;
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

        private IWorldElement? FindElementForBody(IPhysicsBody body)
        {
            return _root?.FindElement(element =>
            {
                var component = element.GetComponent<PhysicsBodyComponent>();
                return component?.Body != null && ReferenceEquals(component.Body, body);
            });
        }

        private (Vector3 origin, Vector3 direction, Quaternion rotation) CameraAim()
        {
            if (_desktopCamera == null)
                return (Vector3.Zero, -Vector3.UnitZ, Quaternion.Identity);

            return PoseOf(_desktopCamera.WorldTransform);
        }

        private (Vector3 origin, Vector3 direction, Quaternion rotation) HandAim(IWorldElement hand)
            => PoseOf(hand.WorldTransform);

        /// <summary>Extract a position, forward (-Z) and rotation from a world
        /// matrix without trusting its scale. Hand visualisers and models often
        /// carry a scale on the element that would corrupt a plain
        /// <see cref="Matrix4x4.Decompose"/>.</summary>
        private static (Vector3 origin, Vector3 direction, Quaternion rotation) PoseOf(Matrix4x4 matrix)
        {
            var origin = new Vector3(matrix.M41, matrix.M42, matrix.M43);

            var right = new Vector3(matrix.M11, matrix.M12, matrix.M13);
            var up = new Vector3(matrix.M21, matrix.M22, matrix.M23);
            var back = new Vector3(matrix.M31, matrix.M32, matrix.M33);

            if (right.LengthSquared() > 1e-8f) right = Vector3.Normalize(right); else right = Vector3.UnitX;
            if (up.LengthSquared() > 1e-8f) up = Vector3.Normalize(up); else up = Vector3.UnitY;
            if (back.LengthSquared() > 1e-8f) back = Vector3.Normalize(back); else back = Vector3.UnitZ;

            // Re-orthogonalise so a non-uniform scale cannot leave a skewed basis.
            var forward = -back;
            var correctedRight = Vector3.Normalize(Vector3.Cross(up, back));
            var correctedUp = Vector3.Cross(back, correctedRight);

            var basis = new Matrix4x4(
                correctedRight.X, correctedRight.Y, correctedRight.Z, 0f,
                correctedUp.X, correctedUp.Y, correctedUp.Z, 0f,
                back.X, back.Y, back.Z, 0f,
                0f, 0f, 0f, 1f);

            var rotation = Quaternion.CreateFromRotationMatrix(basis);
            return (origin, Vector3.Normalize(forward), rotation);
        }
    }
}
