using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Scene;
using V12.Components;
using V12.Core.Core.Interfaces;
using V12.Core.Diagnostics;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;

namespace V12.Core.Systems
{
    public class PhysicsLocomotionSystem : IGameService
    {
        private GameRoot _gameRoot;
        private IPhysicsBackend? _physics;

        /// <summary>Per-element airborne latch used for the dynamic-body ground check.</summary>
        private struct AirState { public bool Airborne; public bool Falling; }
        private readonly Dictionary<long, AirState> _airStates = new();

        public PhysicsLocomotionSystem(GameRoot gameRoot)
        {
            _gameRoot = gameRoot;
        }

        public void Initialize(GameRoot g)
        {
            // GameRoot picks the highest-priority registered backend. A host
            // can supply a fallback; the highest-priority backend wins.
            _physics = g.PhysicsBackend;
            if (_physics == null) return;

            // A backend may need one-time setup. The service Initialize
            // methods are idempotent.
            if (_physics is IGameService service) service.Initialize(g);

            // PhysicsLocomotionSystem owns the step order.
            _physics.AutoStep = false;
        }
        public void Update(GameRoot g) {}
        public void Update(float deltaTime)
        {
            if (_physics == null) return;

            using var _zone = V12Profiler.BeginZone("Physics.Locomotion.Update", V12Profiler.Colors.Physics);

            // Step physics before reading body state. Backends that advance
            // themselves (AutoStep) are skipped.
            if (!_physics.AutoStep)
            {
                using (V12Profiler.BeginZone("Physics.Locomotion.Step", V12Profiler.Colors.Physics))
                    _physics.Step(deltaTime);
            }

            // Process every hydrated session. A client's world is not in
            // ActiveWorlds, but it still needs bodies: dynamic ones for the
            // elements it simulates, kinematic followers for everything else.
            using (V12Profiler.BeginZone("Physics.Locomotion.SyncWorlds", V12Profiler.Colors.Physics))
            {
                foreach (var session in _gameRoot.WorldManager.Sessions)
                {
                    if (!session.Applied.Hydrated) continue;

                    bool active = session.Applied.Simulated;
                    bool replica = !active
                        && session.Authority == WorldAuthority.Remote
                        && session.SimulateRemoteWorld;
                    if (!active && !replica) continue;

                    var world = session.World;
                    if (!world.TickingEnabled) continue;
                    ProcessWorld(world, session, deltaTime);
                }
            }
        }

        private void ProcessWorld(World world, WorldSession session, float deltaTime)
        {
            using var _zone = V12Profiler.BeginZone("Physics.Locomotion.ProcessWorld", V12Profiler.Colors.Physics);
            int bodyCount = 0;

            foreach (var element in world.Enumerate())
            {
                var bodyComp = element.GetComponent<PhysicsBodyComponent>();
                if (bodyComp == null)
                    continue;
                bodyCount++;

                // An occupant owns the pose: the body was released on suspend and
                // must not be recreated until the seat releases the element.
                if (bodyComp.SimulationSuspended)
                {
                    if (bodyComp.Body != null)
                    {
                        _physics!.DestroyBody(bodyComp.Body);
                        bodyComp.Body = null;
                    }

                    _airStates.Remove(element.Id);
                    continue;
                }

                // Authority is per element and can change at runtime (grab,
                // release, reclaim). Rebuild the body when the role flips rather
                // than converting a dynamic body into a kinematic follower in
                // place, which would lose the inertia the dynamic body needs.
                bool replicated = !session.IsSimulatedLocally(element);
                if (bodyComp.IsReplicated != replicated)
                {
                    if (bodyComp.Body != null)
                    {
                        _physics!.DestroyBody(bodyComp.Body);
                        bodyComp.Body = null;
                    }
                    bodyComp.IsReplicated = replicated;
                    _airStates.Remove(element.Id);
                }

                // Host-replicated body: never simulate locally. Create a kinematic
                // follower so the client keeps a collidable presence, and drive it
                // from the authoritative element pose each tick.
                if (bodyComp.IsReplicated)
                {
                    Vector3 trans;
                    Quaternion rot;
                    var wt = element.WorldTransform;
                    if (!Matrix4x4.Decompose(wt, out _, out rot, out trans))
                    {
                        trans = element.LocalTransform.Position;
                        rot = element.LocalTransform.Rotation;
                    }

                    if (bodyComp.Body == null)
                    {
                        var collider = element.GetComponent<ColliderComponent>();
                        var shape = collider?.Shape ?? MeshShape.Box;
                        var size = collider != null
                            ? new Vector3(collider.Width, collider.Height, collider.Depth)
                            : new Vector3(1f, 2f, 1f);
                        var desc = new PhysicsBodyDesc(
                            trans, rot == default ? Quaternion.Identity : rot,
                            shape, size,
                            mass: 1f,
                            type: PhysicsBodyType.Kinematic,
                            gravityScale: bodyComp.GravityScale);
                        if (shape == MeshShape.Custom)
                            desc.Mesh = FindColliderMesh(element);
                        bodyComp.Body = _physics.CreateBody(desc);
                    }
                    else
                    {
                        bodyComp.Body.Position = trans;
                        bodyComp.Body.Rotation = rot;
                    }
                    continue;
                }

                // Client-held element on the host is gone: a grabbed element is
                // delegated to the grabbing client through EntityAuthorityStore,
                // which makes the element a replica here and takes the follower
                // branch above. The old ClientHeld RPC path was dead in sessions.

                var loco = element.GetComponent<LocomotionComponent>();
                var playerComp = element.GetComponent<PlayerComponent>();
                var rigid = element.GetComponent<RigidBodyComponent>();
                var bodyType = ResolveBodyType(bodyComp, loco, rigid, element);

                // A socket owns this element's pose. Keep a collidable body so the
                // item can still be aimed at and grabbed, but do not simulate it
                // or let its transform drive the socket.
                if (bodyComp.IsSocketSuspended)
                {
                    var lt = element.LocalTransform;
                    if (bodyComp.Body == null)
                    {
                        var collider = element.GetComponent<ColliderComponent>();
                        var shape = collider?.Shape ?? MeshShape.Box;
                        var size = collider != null
                            ? new Vector3(collider.Width, collider.Height, collider.Depth)
                            : new Vector3(1f, 2f, 1f);
                        var desc = new PhysicsBodyDesc(
                            lt.Position,
                            lt.Rotation == default ? Quaternion.Identity : lt.Rotation,
                            shape, size,
                            mass: 1f,
                            type: PhysicsBodyType.Kinematic,
                            isTrigger: collider?.IsTrigger ?? false,
                            gravityScale: 0f);
                        if (shape == MeshShape.Custom)
                            desc.Mesh = FindColliderMesh(element);
                        bodyComp.Body = _physics.CreateBody(desc);
                    }
                    else
                    {
                        bodyComp.Body.Position = lt.Position;
                        bodyComp.Body.Rotation =
                            lt.Rotation == default ? Quaternion.Identity : lt.Rotation;
                    }

                    continue;
                }

                // Create a physics body for every element with a PhysicsBodyComponent,
                // regardless of whether it also has a LocomotionComponent.
                if (bodyComp.Body == null)
                {
                    var lt = element.LocalTransform;
                    var collider = element.GetComponent<ColliderComponent>();
                    var shape = collider?.Shape ?? MeshShape.Box;
                    var size = collider != null
                        ? new Vector3(collider.Width, collider.Height, collider.Depth)
                        : new Vector3(1f, 2f, 1f);
                    var desc = new PhysicsBodyDesc(
                        lt.Position, lt.Rotation == default ? Quaternion.Identity : lt.Rotation,
                        shape, size,
                        mass: rigid?.Mass ?? 1f,
                        type: bodyType,
                        isTrigger: collider?.IsTrigger ?? false,
                        gravityScale: rigid?.GravityScale ?? bodyComp.GravityScale,
                        linearDamping: rigid?.LinearDamping ?? 0f,
                        angularDamping: rigid?.AngularDamping ?? 0f,
                        canSleep: rigid?.CanSleep ?? true,
                        lockRotation: bodyComp.LockRotation,
                        groundProbeDistance: bodyComp.GroundProbeDistance);
                    if (shape == MeshShape.Custom)
                        desc.Mesh = FindColliderMesh(element);
                    bodyComp.Body = _physics.CreateBody(desc);
                    bodyComp.ApplyPendingVelocity();

                    // Host-authoritative movement reaches peers through the
                    // element update path: LocalTransform marks the element dirty
                    // and WorldElementUpdate carries the pose. Player pose is
                    // replicated via RemotePlayerManager, so the local player is
                    // skipped to avoid redundant traffic.
                    if (playerComp != null)
                    {
                        Console.WriteLine($"[PhysicsLocomotionSystem] Created physics body for player at ({lt.Position.X:F2}, {lt.Position.Y:F2}, {lt.Position.Z:F2})");
                    }
                }

                if (bodyComp.Body == null)
                    continue;

                if (bodyType == PhysicsBodyType.Character)
                {
                    // Character controller: the backend runs its collide-and-slide
                    // movement from LinearVelocity. Game code owns that velocity;
                    // LocomotionComponent, when present, is only a legacy driver.
                    var lt = element.LocalTransform;
                    if (loco != null)
                        bodyComp.Body.LinearVelocity = loco.Velocity;
                    lt.Position = bodyComp.Body.Position;
                    element.LocalTransform = lt;
                    if (loco != null)
                        loco.IsGrounded = bodyComp.Body.IsOnFloor;
                    if (!bodyComp.Body.LockRotation)
                        bodyComp.Body.Rotation = lt.Rotation;
                }
                else if (bodyType is PhysicsBodyType.Static or PhysicsBodyType.Kinematic)
                {
                    // Static/kinematic: element transform drives the physics body.
                    // Continuous movers (planets, platforms) are velocity-driven so
                    // contacts see their surface speed; Bepu integrates the pose from
                    // that velocity, so do not write the pose as well.
                    // Everything else teleports, or slides along walls via
                    // BodyTestMotion. Nested kinematic bodies (e.g. grabbed boxes
                    // re-parented to a hand, whose local transform is identity) are
                    // always teleported.
                    var lt = element.LocalTransform;
                    var current = bodyComp.Body.Position;
                    var desired = lt.Position;

                    if (element.Parent == null && bodyComp.ContinuousKinematicMotion)
                    {
                        var delta = desired - current;
                        if (delta.LengthSquared() > 1e-8f)
                            _physics.MoveKinematic(bodyComp.Body, delta, deltaTime);
                        else if (bodyComp.Body.LinearVelocity.LengthSquared() > 1e-8f)
                            bodyComp.Body.LinearVelocity = Vector3.Zero;
                    }
                    else if (element.Parent == null)
                    {
                        var delta = desired - current;
                        if (delta.LengthSquared() > 1e-8f)
                        {
                            var applied = _physics.MoveKinematic(bodyComp.Body, delta);
                            lt.Position = current + applied;
                            element.LocalTransform = lt;
                        }
                        else if (bodyComp.Body.LinearVelocity.LengthSquared() > 1e-8f)
                        {
                            // A body that has stopped must not keep last tick's
                            // contact velocity, or it drags whatever rests on it.
                            bodyComp.Body.LinearVelocity = Vector3.Zero;
                        }
                    }
                    else
                    {
                        bodyComp.Body.Position = desired;
                    }
                    bodyComp.Body.Rotation = lt.Rotation;
                }
                else
                {
                    // Dynamic: driven by the physics backend.
                    // V12 only syncs XZ; the backend handles Y (gravity + jump).
                    bool jumped = false;
                    if (loco != null && bodyComp.SyncLocomotionVelocity)
                    {
                        if (loco.Velocity.Y > 0.1f)
                        {
                            // Jump: apply upward impulse (gravity then bends the arc).
                            bodyComp.Body.AddImpulse(new Vector3(0, loco.Velocity.Y, 0));
                            loco.Velocity = new Vector3(loco.Velocity.X, 0, loco.Velocity.Z);
                            jumped = true;
                        }

                        // Sync XZ from V12 while preserving the body's vertical velocity.
                        // This MUST be read after the impulse above — a copy taken before
                        // it would overwrite the jump velocity and cancel the jump.
                        var currentBodyVel = bodyComp.Body.LinearVelocity;
                        bodyComp.Body.LinearVelocity = new Vector3(loco.Velocity.X, currentBodyVel.Y, loco.Velocity.Z);
                        
                        if (playerComp != null && (MathF.Abs(loco.Velocity.X) > 0.01f || MathF.Abs(loco.Velocity.Z) > 0.01f))
                        {
                            // Console.WriteLine($"[PhysicsLocomotionSystem] Setting player body velocity: ({loco.Velocity.X:F2}, {currentBodyVel.Y:F2}, {loco.Velocity.Z:F2})");
                        }
                    }

                    var lt = element.LocalTransform;
                    lt.Position = bodyComp.Body.Position;

                    var isPlayer = playerComp != null;
                    if (!isPlayer && !bodyComp.Body.LockRotation)
                        lt.Rotation = bodyComp.Body.Rotation;

                    element.LocalTransform = lt;

                    if (loco != null)
                    {
                        var readVel = bodyComp.Body.LinearVelocity;
                        loco.Velocity = new Vector3(readVel.X, 0, readVel.Z);

                        // Grounded latch. Velocity alone can't tell "resting" apart from
                        // "slow at the apex of a jump" (both have Y≈0), so the old
                        // `readVel.Y > -1` test reported grounded mid-air and allowed
                        // jump spam. Latch airborne on a jump or on clearly falling, and
                        // only clear it once we have been falling and then come to rest.
                        var state = _airStates.TryGetValue(element.Id, out var s) ? s : default;
                        if (jumped) { state.Airborne = true; state.Falling = false; }
                        if (state.Airborne)
                        {
                            if (readVel.Y < -0.5f) state.Falling = true;
                            if (state.Falling && MathF.Abs(readVel.Y) < 0.2f) { state.Airborne = false; state.Falling = false; }
                        }
                        else if (readVel.Y < -0.5f)
                        {
                            state.Airborne = true;
                            state.Falling = true;
                        }
                        _airStates[element.Id] = state;
                        loco.IsGrounded = !state.Airborne;
                    }
                }
            }

            if (V12Profiler.IsEnabled)
                _zone.SetText($"{bodyCount} bodies");
        }

        /// <summary>
        /// Custom colliders need a triangle payload. Prefer the element's
        /// MeshComponent (the authored custom mesh); fall back to any other mesh
        /// renderable so model-backed colliders work too.
        /// </summary>
        private static IMeshRenderable? FindColliderMesh(IWorldElement element)
        {
            var mesh = element.GetComponent<MeshComponent>();
            if (mesh != null) return mesh;
            return element.GetComponent<IMeshRenderable>();
        }

        /// <summary>
        /// Resolves the effective body type. Legacy scenes expressed the character
        /// controller as a kinematic body plus a LocomotionComponent on a root
        /// element; that still maps to <see cref="PhysicsBodyType.Character"/>.
        /// </summary>
        private static PhysicsBodyType ResolveBodyType(
            PhysicsBodyComponent bodyComp, LocomotionComponent? loco,
            RigidBodyComponent? rigid, IWorldElement element)
        {
            bool legacyCharacter = loco != null && element.Parent == null;

            if (bodyComp.BodyType != PhysicsBodyType.Dynamic)
            {
                return bodyComp.BodyType == PhysicsBodyType.Kinematic && legacyCharacter
                    ? PhysicsBodyType.Character
                    : bodyComp.BodyType;
            }

            // RigidBodyComponent.IsKinematic predates PhysicsBodyComponent.BodyType.
            // Honor it when the newer property is still at its default so legacy
            // scenes keep working; an explicit BodyType always wins.
            if (rigid?.IsKinematic == true)
                return legacyCharacter ? PhysicsBodyType.Character : PhysicsBodyType.Kinematic;

            return PhysicsBodyType.Dynamic;
        }
    }
}
