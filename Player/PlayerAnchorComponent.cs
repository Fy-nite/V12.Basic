using System;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;

namespace V12.Basic.Player
{
    /// <summary>
    /// Supplies something the player can physically hold on to: a rope, a ledge,
    /// a ladder rung, a moving handhold. The provider answers "is there a hold
    /// near this hand?" and gets called back every tick while it is held, so it
    /// can move (a swinging rope) or react (bend, sag, break).
    /// </summary>
    public interface IPlayerAnchorProvider
    {
        /// <summary>
        /// True when a hold is within <paramref name="reach"/> of
        /// <paramref name="handWorld"/>. <paramref name="point"/> is the world
        /// position to pin the hand to; <paramref name="tag"/> is opaque and is
        /// handed back to <see cref="OnAnchorHeld"/>.
        /// </summary>
        bool TryGetAnchor(IWorldElement player, Vector3 handWorld, float reach,
            out Vector3 point, out object? tag);

        /// <summary>
        /// Called every tick while the hold is active, after the anchor point for
        /// this tick was read. Apply any reaction here (a rope bends toward the
        /// hand, a branch creaks, a platform tilts).
        /// </summary>
        void OnAnchorHeld(object? tag, Vector3 handWorld, float deltaTime);

        /// <summary>Called once when the hold ends, for any reason.</summary>
        void OnAnchorReleased(object? tag)
        {
        }
    }

    /// <summary>
    /// Physical gripping for any player rig. While the grab input is held and a
    /// <see cref="IPlayerAnchorProvider"/> offers a hold near the hand, this
    /// constrains the player's physics body to a kinematic anchor placed at that
    /// world point. The solver drags the body toward the hold, so moving the
    /// tracked hand down relative to the body climbs it - the Boneworks pull-up,
    /// with no locomotion-mode switch and no parenting.
    /// <para>
    /// The player's own input authority is dropped while anchored
    /// (<see cref="PlayerRigComponent.InputAuthority"/>), otherwise the walk mode
    /// rewrites the velocity every tick and the grab loses the fight.
    /// </para>
    /// <para>
    /// Requires the owner to have a dynamic <see cref="PhysicsBodyComponent"/>.
    /// Without a physics backend the component does nothing.
    /// </para>
    /// </summary>
    [ComponentEntry("GAMEPLAY", "Player Anchor", SortOrder = 7, Icon = "hand")]
    public sealed class PlayerAnchorComponent : ScriptableComponent
    {
        /// <summary>Element name of the hand used for the hold.</summary>
        public string HandElementName { get; set; } = "RightHand";

        /// <summary>Fallback hand when <see cref="HandElementName"/> is missing.</summary>
        public string FallbackHandElementName { get; set; } = "LeftHand";

        /// <summary>How close the hand must be to a hold to take it (metres).</summary>
        public float Reach { get; set; } = 0.85f;

        /// <summary>Servo spring frequency in Hz. Stiffer feels more like a grip.</summary>
        public float ServoFrequency { get; set; } = 26f;

        /// <summary>Servo damping ratio. 1 is critically damped.</summary>
        public float ServoDamping { get; set; } = 1f;

        /// <summary>
        /// Hard cap on the servo force in newtons. Stops a yank launching the
        /// player, and is the natural place to implement a heavy player.
        /// </summary>
        public float MaxForce { get; set; } = 1200f;

        /// <summary>Input authority while hanging. Low so the hold owns the body.</summary>
        public float AnchoredInputAuthority { get; set; } = 0.12f;

        /// <summary>Let go when the body ends up this far from the hold (metres).</summary>
        public float MaxStretch { get; set; } = 2.5f;

        /// <summary>Radius of the invisible anchor body.</summary>
        public float AnchorRadius { get; set; } = 0.05f;

        /// <summary>
        /// Height above the body used as the "hand" when the scene has no hand
        /// element (desktop, no XR rig). Ignored when a hand element exists.
        /// </summary>
        public float DesktopHandHeight { get; set; } = 1.4f;

        /// <summary>
        /// Flat-mode climb: while anchored with no hand element, pushing forward
        /// pulls the virtual hand DOWN toward the body at this speed (m/s), which
        /// lifts the body. XR ignores this and uses the tracked hand.
        /// </summary>
        public float DesktopHaulSpeed { get; set; } = 1.6f;

        /// <summary>
        /// How far in front of the body the flat-mode hand sits. Without it the
        /// hand is directly overhead, the servo parks the head on the rope, and
        /// the rope's own geometry fills the camera.
        /// </summary>
        public float DesktopHandForward { get; set; } = 0.9f;

        private PlayerRigComponent? _rig;
        private PhysicsBodyComponent? _physics;
        private IPhysicsBackend? _backend;
        private IPlayerAnchorProvider? _provider;
        private IWorldElement? _hand;
        private IPhysicsBody? _anchorBody;
        private IPhysicsConstraint? _constraint;
        private object? _tag;
        private bool _held;
        private bool _wasGrab;
        private float _desktopReach;

        /// <summary>True while a hold is active.</summary>
        public bool IsAnchored => _constraint is { IsValid: true };

        /// <summary>World point currently held, when anchored.</summary>
        public Vector3 AnchorPoint { get; private set; }

        public override void Update(float deltaTime)
        {
            if (Owner == null) return;

            _rig ??= Owner.GetComponent<PlayerRigComponent>();
            _physics ??= Owner.GetComponent<PhysicsBodyComponent>();
            _backend ??= GameRoot.Instance?.Registry.Get<IPhysicsBackend>();
            _hand ??= FindHand();

            if (_rig == null || _physics?.Body == null || _backend == null)
                return;

            bool grab = _rig.Intent.Grab;
            bool pressed = grab && !_wasGrab;
            _wasGrab = grab;

            if (!_held)
            {
                if (grab && TryAcquire())
                    Hold(deltaTime);
                return;
            }

            if (!grab)
            {
                Release();
                return;
            }

            Hold(deltaTime);
        }

        private bool TryAcquire()
        {
            _provider ??= FindProvider();
            if (_provider == null) return false;

            var handWorld = HandWorld();
            if (!_provider.TryGetAnchor(Owner!, handWorld, Reach, out var point, out var tag))
                return false;

            var desc = new PhysicsBodyDesc(
                point, Quaternion.Identity, MeshShape.Sphere,
                new Vector3(AnchorRadius * 2f), 0f, PhysicsBodyType.Kinematic,
                gravityScale: 0f, canSleep: false)
            {
                // The anchor is a kinematic helper of the grabbed body: give it
                // the same collision mask the player body has, or a mask swap
                // (doorway) would leave the anchor in a different collision world.
                CollisionMask = _physics!.Body!.CollisionMask,
            };
            _anchorBody = _backend!.CreateBody(desc);
            if (_anchorBody == null) return false;

            var body = _physics!.Body!;
            var localA = LocalOffset(body, handWorld);
            _constraint = _backend.CreateBallSocketServo(
                body, localA, _anchorBody, Vector3.Zero,
                ServoFrequency, ServoDamping, MaxForce);
            if (_constraint == null)
            {
                _backend.DestroyBody(_anchorBody);
                _anchorBody = null;
                return false;
            }

            _tag = tag;
            _held = true;
            AnchorPoint = point;
            _rig!.InputAuthority = Math.Clamp(AnchoredInputAuthority, 0f, 1f);
            return true;
        }

        private void Hold(float deltaTime)
        {
            if (_constraint is not { IsValid: true } || _anchorBody == null)
            {
                Release();
                return;
            }

            // Flat mode has no tracked hand, so forward raises the virtual hand
            // instead: the hold then drags the body up along the rope.
            if (_hand == null && _rig!.Intent.Move.Y > 0.1f)
                _desktopReach += DesktopHaulSpeed * deltaTime;

            var handWorld = HandWorld();
            var body = _physics!.Body!;

            // Let the hold move (a swinging rope) before pinning to it.
            if (_provider!.TryGetAnchor(Owner!, handWorld, MaxStretch, out var point, out var tag))
            {
                AnchorPoint = point;
                if (tag != null) _tag = tag;
            }

            _anchorBody.Position = AnchorPoint;
            if (_anchorBody.CollisionMask != body.CollisionMask)
                _backend!.SetCollisionMask(_anchorBody, body.CollisionMask);

            var localA = LocalOffset(body, handWorld);
            _backend!.UpdateBallSocketServo(_constraint, localA, Vector3.Zero);
            _provider.OnAnchorHeld(_tag, handWorld, deltaTime);

            // Too far from the hold: the hand slipped.
            if (Vector3.Distance(body.Position, AnchorPoint) > MaxStretch)
                Release();
        }

        private void Release()
        {
            if (_constraint != null)
                _backend?.RemoveConstraint(_constraint);
            if (_anchorBody != null)
                _backend?.DestroyBody(_anchorBody);

            if (_held && _provider != null)
                _provider.OnAnchorReleased(_tag);

            _constraint = null;
            _anchorBody = null;
            _tag = null;
            _held = false;
            _desktopReach = 0f;

            if (_rig != null)
                _rig.InputAuthority = 1f;
        }

        public override void OnDetach(IWorldElement worldElement)
        {
            Release();
            _provider = null;
            _hand = null;
            _backend = null;
            base.OnDetach(worldElement);
        }

        private static Vector3 LocalOffset(IPhysicsBody body, Vector3 worldPoint)
        {
            var inverse = Quaternion.Conjugate(body.Rotation);
            return Vector3.Transform(worldPoint - body.Position, inverse);
        }

        private IWorldElement? FindHand()
        {
            var root = Owner!.Parent ?? Owner;
            return root.FindChildByNameRecursive(HandElementName)
                ?? root.FindChildByNameRecursive(FallbackHandElementName);
        }

        /// <summary>
        /// The point treated as the gripping hand. With no hand element (desktop,
        /// no XR rig) it is a point above the body, so proximity grabbing still
        /// works flat.
        /// </summary>
        private Vector3 HandWorld()
        {
            if (_hand != null)
                return WorldPos(_hand);

            var body = _physics!.Body!;
            float yaw = _rig?.Body.Yaw ?? 0f;
            var forward = new Vector3(-MathF.Sin(yaw), 0f, -MathF.Cos(yaw));
            // Hauling pulls the hand DOWN toward the body; the constraint then
            // lifts the body to keep the hand on the hold.
            float height = MathF.Max(0.4f, DesktopHandHeight - _desktopReach);
            return body.Position
                   + new Vector3(0f, height, 0f)
                   + forward * DesktopHandForward;
        }

        private IPlayerAnchorProvider? FindProvider()
        {
            var root = GameRoot.Instance;
            if (root == null) return null;

            foreach (var element in root.FindElementsWithComponent<IComponent>())
            {
                foreach (var component in element.Components)
                {
                    if (component is IPlayerAnchorProvider provider)
                        return provider;
                }
            }

            return null;
        }

        private static Vector3 WorldPos(IWorldElement el)
        {
            var m = el.WorldTransform;
            return new Vector3(m.M41, m.M42, m.M43);
        }
    }
}
