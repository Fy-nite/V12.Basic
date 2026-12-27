using System;
using System.Numerics;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
using V12.Basic.Launcher;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Networking;
using V12.Core.Persistence;

namespace V12.Basic.Components
{
    /// <summary>
    /// Attaches a backend physics body to an element. Bodies may be nested at
    /// any depth: they are created at the element's composed world pose with
    /// world-scaled colliders, and the physics system converts simulated world
    /// poses back to parent-local ones. A nested dynamic body rides authored
    /// motion of a pure transform group (or a static/kinematic ancestor);
    /// under a dynamic ancestor it stays independent physics and needs a joint
    /// to follow that ancestor. The one unsupported layout is a sheared or
    /// mirrored ancestor, whose world matrix no local pose can reproduce.
    /// </summary>
    [ComponentEntry("PHYSICS", "Physics Body", SortOrder = 3, Icon = "atom")]
    public class PhysicsBodyComponent : ComponentBase, IFloatingOriginAware, ISocketPhysics, IComponentSaveState
    {
        /// <summary>
        /// The runtime physics body instance, provided by the active physics backend.
        /// This is a backend-specific object that cannot be serialized: it contains
        /// process-local handles and is recreated on the receiver side from the
        /// component's transform and settings.
        /// </summary>
        [BsonIgnore]
        public IPhysicsBody? Body { get; set; }

        /// <summary>
        /// Collision mask override for this body. 0 (the default) inherits the
        /// owning world session's <see cref="WorldSession.PhysicsMask"/>; a non-zero
        /// value replaces it and is applied at runtime (metadata only, no body
        /// rebuild). Runtime state, not saved or replicated.
        /// </summary>
        [BsonIgnore]
        public uint CollisionMask { get; set; }

        /// <summary>
        /// Generic physics mode. Set <see cref="PhysicsBodyType.Character"/> for a
        /// move-and-slide controller; gameplay code then drives it by writing
        /// <see cref="LinearVelocity"/> each tick.
        /// </summary>
        public PhysicsBodyType BodyType { get; set; } = PhysicsBodyType.Dynamic;

        /// <summary>Legacy alias for <see cref="BodyType"/>. Not serialized.</summary>
        [BsonIgnore]
        public bool IsKinematic
        {
            get => BodyType is PhysicsBodyType.Static or PhysicsBodyType.Kinematic or PhysicsBodyType.Character;
            set => BodyType = value ? PhysicsBodyType.Kinematic : PhysicsBodyType.Dynamic;
        }

        /// <summary>Gravity multiplier used when no <see cref="RigidBodyComponent"/> is present.</summary>
        public float GravityScale { get; set; } = 1f;

        /// <summary>
        /// Distance of the ground probe that feeds <c>IPhysicsBody.IsOnFloor</c>.
        /// Zero keeps the backend default (character controllers probe half their
        /// height plus 0.15m; dynamic bodies do not probe). Set it on a dynamic
        /// character capsule so jumping and platform carry can read grounded state.
        /// </summary>
        public float GroundProbeDistance { get; set; }

        /// <summary>
        /// When true, a top-level kinematic body is driven as continuous motion:
        /// the engine publishes its step velocity and lets the backend integrate the
        /// pose, so contacts see the surface speed and a rider is carried along.
        /// Use it for planets, platforms and other scripted movers. Leave false for
        /// bodies that must teleport or collide-and-slide (XR player, grabbed props).
        /// </summary>
        public bool ContinuousKinematicMotion { get; set; }

        /// <summary>
        /// When true (default) a <c>LocomotionComponent</c> writes its XZ velocity
        /// into this dynamic body every tick. Set false for a vessel or vehicle
        /// whose physics velocity must be preserved (orbital motion, spherical
        /// gravity, scripted flight).
        /// </summary>
        public bool SyncLocomotionVelocity { get; set; } = true;

        private Vector3 _pendingVelocity;

        /// <summary>
        /// Convenience pass-through to the runtime body's linear velocity. Values
        /// written before the backend body exists are queued and applied on creation,
        /// so gameplay code can set velocity in the same tick it adds the component.
        /// </summary>
        [BsonIgnore]
        public Vector3 LinearVelocity
        {
            get => Body?.LinearVelocity ?? _pendingVelocity;
            set
            {
                if (Body != null) Body.LinearVelocity = value;
                else _pendingVelocity = value;
            }
        }

        public void SaveState(BsonDocument state)
        {
            var linear = Body?.LinearVelocity ?? _pendingVelocity;
            if (linear != Vector3.Zero)
                state["LinearVelocity"] = Vector(linear);

            var angular = Body?.AngularVelocity ?? Vector3.Zero;
            if (angular != Vector3.Zero)
                state["AngularVelocity"] = Vector(angular);
        }

        public void LoadState(BsonDocument state)
        {
            if (state.TryGetValue("LinearVelocity", out var linear) && linear.IsBsonDocument)
            {
                float x = (float)linear["X"].ToDouble();
                float y = (float)linear["Y"].ToDouble();
                float z = (float)linear["Z"].ToDouble();
                LinearVelocity = new Vector3(x, y, z);
            }

            if (state.TryGetValue("AngularVelocity", out var angular) && angular.IsBsonDocument && Body is not null)
            {
                float x = (float)angular["X"].ToDouble();
                float y = (float)angular["Y"].ToDouble();
                float z = (float)angular["Z"].ToDouble();
                AngularVelocity = new Vector3(x, y, z);
            }
        }

        private static BsonDocument Vector(Vector3 value) => new()
        {
            ["X"] = value.X,
            ["Y"] = value.Y,
            ["Z"] = value.Z,
        };

        /// <summary>Applies a velocity written before the backend body existed.</summary>
        internal void ApplyPendingVelocity()
        {
            if (Body == null || _pendingVelocity == Vector3.Zero) return;
            Body.LinearVelocity = _pendingVelocity;
            _pendingVelocity = Vector3.Zero;
        }

        /// <summary>Keep the body upright and ignore angular motion.</summary>
        public bool LockRotation { get; set; }

        /// <summary>Convenience pass-through to the runtime body's angular velocity.</summary>
        [BsonIgnore]
        public Vector3 AngularVelocity
        {
            get => Body?.AngularVelocity ?? Vector3.Zero;
            set { if (Body != null) Body.AngularVelocity = value; }
        }

        /// <summary>True while a character controller is resting on the ground.</summary>
        [BsonIgnore]
        public bool IsOnFloor => Body?.IsOnFloor ?? false;

        /// <summary>Applies a continuous force (N) for the next physics step.</summary>
        public void AddForce(Vector3 force) => Body?.AddForce(force);

        /// <summary>Applies an instantaneous linear impulse (kg*m/s).</summary>
        public void AddImpulse(Vector3 impulse) => Body?.AddImpulse(impulse);

        /// <summary>Applies a continuous torque (N*m) for the next physics step.</summary>
        public void AddTorque(Vector3 torque) => Body?.AddTorque(torque);

        /// <summary>Applies an instantaneous angular impulse (kg*m^2/s).</summary>
        public void AddAngularImpulse(Vector3 impulse) => Body?.AddAngularImpulse(impulse);

        /// <summary>Runtime mass. Changing it recomputes the body inertia from its shape.</summary>
        public float BodyMass
        {
            get => Body?.Mass ?? 0f;
            set { if (Body != null) Body.Mass = value; }
        }

        /// <summary>
        /// True when this element was replicated from the host (received via WorldSync
        /// or a WorldDelta create). Followers on a client must not locally simulate
        /// replicated bodies — they run as kinematic followers driven by the pose of
        /// whichever peer simulates the element. Runtime-only, never serialized.
        /// </summary>
        [BsonIgnore]
        public bool IsReplicated { get; set; }

        /// <summary>
        /// True while an occupant (a seat, a cutscene, a scripted mount) owns the
        /// element pose. Suspension destroys the backend body so a housed player
        /// capsule cannot push its carrier, and the physics system skips the
        /// element until <see cref="ResumeSimulation"/> recreates the body from
        /// the element transform.
        /// </summary>
        [BsonIgnore]
        public bool SimulationSuspended { get; private set; }

        /// <summary>
        /// Stops simulating this body and releases it. The element pose is then
        /// written by whatever suspended it (a seat). Idempotent; safe to call
        /// from a component tick that runs before the physics step.
        /// </summary>
        public void SuspendSimulation()
        {
            if (SimulationSuspended)
                return;

            SimulationSuspended = true;
            ReleaseBody();
        }

        /// <summary>
        /// Resumes simulation. The backend body is recreated on the next physics
        /// tick from the element's current transform, collider and rigid-body
        /// settings, so place the element at the desired pose first.
        /// </summary>
        public void ResumeSimulation()
        {
            SimulationSuspended = false;
        }

        private void ReleaseBody()
        {
            if (Body is null)
                return;

            try
            {
                GameRoot.Instance?.Registry.Get<IPhysicsBackend>()?.DestroyBody(Body);
            }
            catch
            {
                // Teardown must not throw: the backend may already be gone.
            }

            Body = null;
        }

        [BsonIgnore] private bool _socketSuspended;
        [BsonIgnore] private bool _socketWasKinematic;
        [BsonIgnore] private float _socketGravityScale = 1f;

        /// <summary>True while a socket owns this element's pose.</summary>
        [BsonIgnore]
        public bool IsSocketSuspended => _socketSuspended;

        /// <summary>
        /// Socket suspension: keep the collider alive so the item stays
        /// ray-hittable and grabbable, but stop gravity and simulation while it
        /// sits in the socket. The serialized body settings are never mutated, so
        /// saving the world while an item is socketed cannot bake the suspended
        /// state into the scene.
        /// </summary>
        public void OnSocketInserted(SocketComponent socket)
        {
            if (_socketSuspended)
                return;

            _socketSuspended = true;
            _socketGravityScale = Body?.GravityScale ?? GravityScale;

            if (Body != null)
            {
                _socketWasKinematic = !Body.IsDynamic;
                Body.SetKinematic(true);
                Body.GravityScale = 0f;
                Body.LinearVelocity = Vector3.Zero;
                Body.AngularVelocity = Vector3.Zero;

                var pose = Owner?.WorldTransform ?? Matrix4x4.Identity;
                if (Matrix4x4.Decompose(pose, out _, out var rotation, out var position))
                {
                    Body.Position = position;
                    Body.Rotation = rotation == default ? Quaternion.Identity : rotation;
                }
            }
        }

        public void OnSocketEjected(SocketComponent socket)
        {
            if (!_socketSuspended)
                return;

            _socketSuspended = false;

            if (Body != null)
            {
                Body.SetKinematic(_socketWasKinematic);
                Body.GravityScale = _socketGravityScale;
                Body.LinearVelocity = Vector3.Zero;
                Body.AngularVelocity = Vector3.Zero;
            }
        }

        public PhysicsBodyComponent() { }

        /// <summary>
        /// Release the backend body. Without this the simulation keeps the body
        /// alive (and colliding) after its element or component is gone, which is
        /// the leak you get when a world is closed.
        /// </summary>
        public override void OnDetach(IWorldElement worldElement)
        {
            ReleaseBody();
            base.OnDetach(worldElement);
        }

        /// <summary>Move the backend body into the new bubble frame. Relative
        /// positions and velocities stay unchanged.</summary>
        public void OnOriginShift(Vector3 delta)
        {
            Body?.Position -= delta;
        }

        public override IWorldElement BuildUI()
        {
            return new Element();
        }
    }
}
