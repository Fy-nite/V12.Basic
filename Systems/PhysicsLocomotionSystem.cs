using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Player;
using V12.Basic.Scene;
using V12.Components;
using V12.Components.Renderables;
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

        /// <summary>Last observed parent world matrix for nested-body carrying.</summary>
        private struct ParentCarryState
        {
            public Matrix4x4 ParentWorld;
            public bool HasParentWorld;
        }

        private readonly Dictionary<long, ParentCarryState> _parentCarryStates = new();

        /// <summary>Last observed floating-origin state per world, so a rebase
        /// is not mistaken for authored parent motion by nested-body carrying.</summary>
        private struct OriginState
        {
            public int RebaseCount;
            public double X, Y, Z;
        }

        private readonly Dictionary<World, OriginState> _originStates = new();

        /// <summary>Worlds whose bodies were synced on the previous tick. A world
        /// that drops out of that set (paused, hidden, non-ticking) has its bodies
        /// released so it stops colliding with the worlds that are still running.</summary>
        private readonly HashSet<World> _syncedWorlds = new();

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
            // Every physics backend is shared by all worlds, so a world that is
            // not in the processed set must not leave bodies behind: they would
            // keep colliding with the worlds that are still running.
            using (V12Profiler.BeginZone("Physics.Locomotion.SyncWorlds", V12Profiler.Colors.Physics))
            {
                var processed = new List<World>();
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
                    processed.Add(world);
                }

                foreach (var world in _syncedWorlds)
                {
                    if (processed.Contains(world)) continue;
                    DestroyWorldBodies(world);
                }

                _syncedWorlds.Clear();
                foreach (var world in processed)
                    _syncedWorlds.Add(world);
            }
        }

        /// <summary>
        /// A world that stopped being processed (paused, hidden with
        /// <see cref="HiddenWorldPolicy.Paused"/>, non-ticking, or a replica world
        /// with remote simulation off) releases its bodies. They are recreated from
        /// the element poses when the world is processed again, so a dynamic body
        /// never drifts under gravity while its world is frozen.
        /// </summary>
        private void DestroyWorldBodies(World world)
        {
            if (_physics == null) return;

            foreach (var element in world.Enumerate())
            {
                var bodyComp = element.GetComponent<PhysicsBodyComponent>();
                if (bodyComp == null || bodyComp.Body == null) continue;

                _physics.DestroyBody(bodyComp.Body);
                bodyComp.Body = null;
                _airStates.Remove(element.Id);
                _parentCarryStates.Remove(element.Id);
            }
        }

        /// <summary>
        /// The collision mask a body in <paramref name="session"/> gets: the
        /// component override when set, otherwise the session's world mask. 0
        /// means unrestricted, matching the legacy backend default.
        /// </summary>
        private static uint EffectiveMask(PhysicsBodyComponent bodyComp, WorldSession session)
        {
            uint mask = bodyComp.CollisionMask != 0u ? bodyComp.CollisionMask : session.PhysicsMask;
            return mask == 0u ? ~0u : mask;
        }

        /// <summary>Apply a mask change in place; no body or shape is rebuilt.</summary>
        private void ApplyMask(PhysicsBodyComponent bodyComp, WorldSession session)
        {
            if (bodyComp.Body == null || _physics == null) return;
            uint mask = EffectiveMask(bodyComp, session);
            if (bodyComp.Body.CollisionMask == mask) return;
            _physics.SetCollisionMask(bodyComp.Body, mask);
        }

        private void ProcessWorld(World world, WorldSession session, float deltaTime)
        {
            using var _zone = V12Profiler.BeginZone("Physics.Locomotion.ProcessWorld", V12Profiler.Colors.Physics);
            int bodyCount = 0;

            // Floating-origin rebase: the root moved and every body was shifted
            // with it by PhysicsBodyComponent.OnOriginShift. Parent carrying
            // compares world matrices across ticks, so subtract the rebase shift
            // from the previous parent matrix or every nested dynamic body would
            // be carried a second time and thrown out of the bubble.
            Vector3 rebaseShift = Vector3.Zero;
            var origin = world.Origin;
            if (_originStates.TryGetValue(world, out var originState))
            {
                if (world.OriginRebaseCount != originState.RebaseCount)
                {
                    rebaseShift = new Vector3(
                        (float)(origin.X - originState.X),
                        (float)(origin.Y - originState.Y),
                        (float)(origin.Z - originState.Z));
                }
            }
            _originStates[world] = new OriginState
            {
                RebaseCount = world.OriginRebaseCount,
                X = origin.X,
                Y = origin.Y,
                Z = origin.Z,
            };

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
                    // A suspended body is recreated on resume; its old parent
                    // baseline is from before the suspension and would carry the
                    // fresh body by every rebase that happened while seated.
                    _parentCarryStates.Remove(element.Id);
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
                    _parentCarryStates.Remove(element.Id);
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
                        var meshCollider = element.GetComponent<MeshColliderComponent>();
                        var shape = meshCollider != null ? MeshShape.Custom : collider?.Shape ?? MeshShape.Box;
                        var size = WorldColliderSize(element, collider);
                        var desc = new PhysicsBodyDesc(
                            trans, rot == default ? Quaternion.Identity : rot,
                            shape, size,
                            mass: 1f,
                            type: PhysicsBodyType.Kinematic,
                            isTrigger: meshCollider?.IsTrigger ?? collider?.IsTrigger ?? false,
                            gravityScale: bodyComp.GravityScale);
                        if (shape == MeshShape.Custom)
                            ApplyMeshCollider(ref desc, element, meshCollider);
                        desc.CollisionMask = EffectiveMask(bodyComp, session);
                        bodyComp.Body = _physics.CreateBody(desc);
                    }
                    else
                    {
                        bodyComp.Body.Position = trans;
                        bodyComp.Body.Rotation = rot;
                        ApplyMask(bodyComp, session);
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
                var bodyType = ResolveBodyType(bodyComp, loco, rigid);

                // A socket owns this element's pose. Keep a collidable body so the
                // item can still be aimed at and grabbed, but do not simulate it
                // or let its transform drive the socket.
                if (bodyComp.IsSocketSuspended)
                {
                    _parentCarryStates.Remove(element.Id);
                    var collider = element.GetComponent<ColliderComponent>();
                    var meshCollider = element.GetComponent<MeshColliderComponent>();
                    // The backend has no hierarchy, so every body is posed in
                    // world space; TryGetWorldPose composes the parent chain and
                    // falls back to the local pose when a parent cannot be
                    // decomposed. A nested item therefore collides where it draws.
                    TryGetWorldPose(element, out var posePosition, out var poseRotation, out _);

                    if (bodyComp.Body == null)
                    {
                        var shape = meshCollider != null ? MeshShape.Custom : collider?.Shape ?? MeshShape.Box;
                        var size = WorldColliderSize(element, collider);
                        var desc = new PhysicsBodyDesc(
                            posePosition,
                            poseRotation,
                            shape, size,
                            mass: 1f,
                            type: PhysicsBodyType.Kinematic,
                            isTrigger: meshCollider?.IsTrigger ?? collider?.IsTrigger ?? false,
                            gravityScale: 0f);
                        if (shape == MeshShape.Custom)
                            ApplyMeshCollider(ref desc, element, meshCollider);
                        desc.CollisionMask = EffectiveMask(bodyComp, session);
                        bodyComp.Body = _physics.CreateBody(desc);
                    }
                    else
                    {
                        bodyComp.Body.Position = posePosition;
                        bodyComp.Body.Rotation = poseRotation;
                        ApplyMask(bodyComp, session);
                    }

                    continue;
                }

                // Create a physics body for every element with a PhysicsBodyComponent,
                // regardless of whether it also has a LocomotionComponent.
                if (bodyComp.Body == null)
                {
                    var collider = element.GetComponent<ColliderComponent>();
                    var meshCollider = element.GetComponent<MeshColliderComponent>();
                    var shape = meshCollider != null ? MeshShape.Custom : collider?.Shape ?? MeshShape.Box;
                    var size = WorldColliderSize(element, collider);
                    // Bodies are created at the element's world pose, whether the
                    // element is the model part a mesh collider sits on or a
                    // primitive nested under a group. A player tree can therefore
                    // live under a planet or a platform; the sync below converts
                    // the simulated pose back to the element's parent-local one.
                    TryGetWorldPose(element, out var bodyPosition, out var bodyRotation, out _);
                    var desc = new PhysicsBodyDesc(
                        bodyPosition, bodyRotation,
                        shape, size,
                        mass: rigid?.Mass ?? 1f,
                        type: bodyType,
                        isTrigger: meshCollider?.IsTrigger ?? collider?.IsTrigger ?? false,
                        gravityScale: rigid?.GravityScale ?? bodyComp.GravityScale,
                        linearDamping: rigid?.LinearDamping ?? 0f,
                        angularDamping: rigid?.AngularDamping ?? 0f,
                        canSleep: rigid?.CanSleep ?? true,
                        lockRotation: bodyComp.LockRotation,
                        groundProbeDistance: bodyComp.GroundProbeDistance);
                    if (shape == MeshShape.Custom)
                        ApplyMeshCollider(ref desc, element, meshCollider);
                    desc.CollisionMask = EffectiveMask(bodyComp, session);
                    bodyComp.Body = _physics.CreateBody(desc);
                    bodyComp.ApplyPendingVelocity();
                    // New backend body: record the parent's current world on the
                    // next carry pass instead of carrying since the old body died.
                    _parentCarryStates.Remove(element.Id);

                    // Host-authoritative movement reaches peers through the
                    // element update path: LocalTransform marks the element dirty
                    // and WorldElementUpdate carries the pose. Player pose is
                    // replicated via RemotePlayerManager, so the local player is
                    // skipped to avoid redundant traffic.
                    if (playerComp != null)
                    {
                        Console.WriteLine($"[PhysicsLocomotionSystem] Created physics body for player at ({bodyPosition.X:F2}, {bodyPosition.Y:F2}, {bodyPosition.Z:F2})");
                    }
                }

                if (bodyComp.Body == null)
                    continue;

                // Mask edits (component override or session mask) apply in place.
                ApplyMask(bodyComp, session);

                if (bodyType == PhysicsBodyType.Character)
                {
                    // Character controller: the backend runs its collide-and-slide
                    // movement from LinearVelocity. Game code owns that velocity;
                    // LocomotionComponent, when present, is only a legacy driver.
                    if (loco != null)
                        bodyComp.Body.LinearVelocity = loco.Velocity;

                    var rotation = bodyComp.Body.Rotation;
                    // Capture the authored world rotation before the write-back
                    // overwrites the local pose: under a rotated parent the
                    // local rotation is a different space from the body's.
                    TryGetWorldPose(element, out _, out var authoredWorldRotation, out _);
                    WriteLocalPose(element, bodyComp.Body.Position, rotation);
                    if (loco != null)
                        loco.IsGrounded = bodyComp.Body.IsOnFloor;
                    if (!bodyComp.Body.LockRotation)
                        bodyComp.Body.Rotation = authoredWorldRotation;
                }
                else if (bodyType is PhysicsBodyType.Static or PhysicsBodyType.Kinematic)
                {
                    // Static/kinematic: element transform drives the physics body.
                    // Continuous movers (planets, platforms) are velocity-driven so
                    // contacts see their surface velocity; Bepu integrates the pose
                    // from that velocity, so do not write the pose as well. That
                    // applies nested too: a mover under a group publishes its
                    // velocity instead of being teleported.
                    // Everything else teleports, or slides along walls via
                    // BodyTestMotion. Nested non-continuous kinematic bodies (e.g.
                    // grabbed boxes re-parented to a hand, whose local transform
                    // is identity) are teleported to the composed world pose.
                    var current = bodyComp.Body.Position;
                    // The element's authored pose is local; the body it drives is in
                    // world space. Compose the parent chain so a nested mover (a
                    // platform under a planet group, a grabbed box in a hand) moves
                    // where it draws.
                    TryGetWorldPose(element, out var desired, out var desiredRotation, out _);

                    if (bodyComp.ContinuousKinematicMotion)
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
                            var lt = element.LocalTransform;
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
                    bodyComp.Body.Rotation = desiredRotation;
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

                    // A nested dynamic body rides authored motion of its parent
                    // group (or of a static/kinematic ancestor): without this
                    // the write-back below would silently cancel parent motion
                    // by re-expressing the body's world pose in the moved
                    // parent's space. Independent bodies under a dynamic
                    // ancestor are not carried - they need joints, not teleports.
                    ApplyParentCarry(element, bodyComp.Body, deltaTime, rebaseShift);

                    // Dynamic: the backend owns the world pose. Write it back as
                    // the element's parent-local pose so a player tree nested
                    // under a group still lands where the body actually is.
                    // A rig-driven player owns its own view rotation (yaw or the
                    // surface basis), so the backend must not overwrite it with
                    // capsule contact rotation.
                    var rotation = bodyComp.Body.Rotation;
                    bool rigOwned = element.GetComponent<PlayerRigComponent>() != null;
                    var isPlayer = playerComp != null || rigOwned;
                    if (!isPlayer && !bodyComp.Body.LockRotation)
                        WriteLocalPose(element, bodyComp.Body.Position, rotation);
                    else
                        WriteLocalPosition(element, bodyComp.Body.Position);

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
        /// Primitive collider size in world units: the authored collider size
        /// scaled by the element's composed world scale. A 1 m box under a 2x
        /// group simulates as a 2 m box (and renders at that size), instead of
        /// using its unscaled local size for the body desc.
        /// </summary>
        private static Vector3 WorldColliderSize(IWorldElement element, ColliderComponent? collider)
        {
            Vector3 size = collider != null
                ? new Vector3(collider.Width, collider.Height, collider.Depth)
                : new Vector3(1f, 2f, 1f);

            if (TryGetWorldPose(element, out _, out _, out Vector3 scale))
            {
                size = new Vector3(
                    size.X * MathF.Abs(scale.X),
                    size.Y * MathF.Abs(scale.Y),
                    size.Z * MathF.Abs(scale.Z));
            }

            return size;
        }

        /// <summary>
        /// Carries a nested dynamic body with authored motion of its parent
        /// chain. The backend has no hierarchy, so without this the write-back
        /// would re-express the body's world pose in the moved parent's space
        /// and silently cancel the parent's movement. The parent delta since
        /// the last tick is applied to the body pose as a positional carry.
        /// Velocity is deliberately not injected: the physics step runs before
        /// this sync, so injected parent velocity would be integrated on top
        /// of next tick's positional carry and double-count the motion. The
        /// body's reported velocity therefore excludes parent motion while
        /// the parent is moving; its pose (and its parent-local pose) stays
        /// exact. Carrying only applies when the nearest body-bearing
        /// ancestor is static/kinematic (or there is none, a pure transform
        /// group); under a dynamic ancestor the body is independent physics
        /// and needs a joint to follow, not a teleport.
        /// </summary>
        private void ApplyParentCarry(IWorldElement element, IPhysicsBody body, float deltaTime,
            Vector3 rebaseShift)
        {
            if (element.Parent is not { } parent || deltaTime <= 0f)
            {
                _parentCarryStates.Remove(element.Id);
                return;
            }

            if (!ParentCarryApplies(parent))
            {
                _parentCarryStates.Remove(element.Id);
                return;
            }

            Matrix4x4 parentWorld = parent.WorldTransform;
            if (!_parentCarryStates.TryGetValue(element.Id, out var state) || !state.HasParentWorld)
            {
                _parentCarryStates[element.Id] = new ParentCarryState { ParentWorld = parentWorld, HasParentWorld = true };
                return;
            }

            // The stored pose is from the previous bubble frame. Apply the same
            // rebase shift the root and bodies received before comparing parent
            // motion, so a floating-origin recentre is not treated as the parent
            // moving and carried on top of OnOriginShift.
            Matrix4x4 previousParent = state.ParentWorld;
            if (rebaseShift != Vector3.Zero)
            {
                previousParent.M41 -= rebaseShift.X;
                previousParent.M42 -= rebaseShift.Y;
                previousParent.M43 -= rebaseShift.Z;
            }

            if (!Matrix4x4.Invert(previousParent, out var inversePrevious))
            {
                _parentCarryStates[element.Id] = new ParentCarryState { ParentWorld = parentWorld, HasParentWorld = true };
                return;
            }

            // Row-vector composition: world = local * parentWorld, so a point
            // fixed in parent space moves by inverse(previous) * current.
            Matrix4x4 delta = inversePrevious * parentWorld;

            Vector3 carriedPosition = Vector3.Transform(body.Position, delta);
            if ((carriedPosition - body.Position).LengthSquared() > 1e-10f)
                body.Position = carriedPosition;

            var rotationDelta = delta;
            rotationDelta.M41 = rotationDelta.M42 = rotationDelta.M43 = 0f;
            if (Matrix4x4.Decompose(rotationDelta, out _, out Quaternion deltaRotation, out _)
                && deltaRotation != Quaternion.Identity)
            {
                var rotationMatrix = Matrix4x4.CreateFromQuaternion(body.Rotation);
                var newRotationMatrix = rotationMatrix * rotationDelta;
                if (Matrix4x4.Decompose(newRotationMatrix, out _, out Quaternion newRotation, out _))
                    body.Rotation = newRotation;
            }

            _parentCarryStates[element.Id] = new ParentCarryState
            {
                ParentWorld = parentWorld,
                HasParentWorld = true,
            };
        }

        private static bool ParentCarryApplies(IWorldElement parent)
        {
            for (IWorldElement? current = parent; current is not null; current = current.Parent)
            {
                if (current.GetComponent<PhysicsBodyComponent>() is { } ancestorBody)
                    return ancestorBody.BodyType is PhysicsBodyType.Static or PhysicsBodyType.Kinematic;
            }

            return true;
        }

        /// <summary>
        /// Writes a simulated world position into the element's local transform.
        /// A root element is a plain copy; a nested one converts through its
        /// parent, so the rendered pose matches the body.
        /// </summary>
        private static void WriteLocalPosition(IWorldElement element, Vector3 worldPosition)
        {
            var local = element.LocalTransform;

            if (ElementSpace.TryWorldToLocal(element, worldPosition, local.Rotation,
                    out var localPosition, out _))
                local.Position = localPosition;
            else
                local.Position = worldPosition;   // undecomposable parent: old behaviour

            element.LocalTransform = local;
        }

        /// <summary>Writes a simulated world pose into the element's local transform.</summary>
        private static void WriteLocalPose(IWorldElement element, Vector3 worldPosition,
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
        /// Custom colliders need a triangle payload. Priority: an imported
        /// model's <see cref="StaticMesh"/> (the actual part geometry), then an
        /// authored custom <see cref="MeshComponent"/>, then any other mesh
        /// renderable with triangles (<see cref="MeshRendererComponent"/>
        /// included, since it delegates to its sibling mesh), and finally a
        /// primitive <see cref="MeshComponent"/>'s generated points. A primitive
        /// MeshComponent must not shadow a StaticMesh on the same element: its
        /// generated box/sphere points are not the model's geometry.
        /// </summary>
        private static IMeshRenderable? FindColliderMesh(IWorldElement element)
        {
            var staticMesh = element.GetComponent<StaticMesh>();
            if (HasTriangles(staticMesh)) return staticMesh;

            var meshComponent = element.GetComponent<MeshComponent>();
            if (meshComponent is { Shape: MeshShape.Custom } && HasTriangles(meshComponent))
                return meshComponent;

            foreach (var candidate in element.GetComponents<IMeshRenderable>())
                if (HasTriangles(candidate)) return candidate;

            return meshComponent ?? staticMesh ?? element.GetComponent<IMeshRenderable>();
        }

        private static bool HasTriangles(IMeshRenderable? mesh)
            => mesh != null
               && mesh.MeshPoints is { Length: >= 3 }
               && mesh.Indices is { Length: >= 3 };

        /// <summary>
        /// Fills a mesh-collider description: the resolved mesh, its world
        /// scale (baked into the backend triangles so a scaled model collides
        /// at render size), and a size from the scaled mesh bounds, which is
        /// what the backend derives its box inertia approximation and its
        /// no-mesh fallback box from.
        ///
        /// With a <see cref="MeshColliderComponent"/>, the mesh is the first
        /// one that component finds. When that mesh lives on a descendant
        /// (the model-root layout), the relative transform between the two
        /// elements is baked into a copy of its points instead, and the
        /// bounds are taken from the baked points.
        /// </summary>
        private static void ApplyMeshCollider(ref PhysicsBodyDesc desc, IWorldElement element,
            MeshColliderComponent? meshCollider = null)
        {
            if (meshCollider != null
                && meshCollider.TryResolveMesh(out var resolvedMesh, out var sourceElement)
                && resolvedMesh != null && sourceElement != null)
            {
                if (!ReferenceEquals(sourceElement, element))
                {
                    var baked = BakeRelativeMesh(resolvedMesh, sourceElement, element);
                    if (baked != null)
                    {
                        desc.Mesh = baked;
                        desc.MeshScale = Vector3.One;
                        desc.Size = MeshBoundsSize(baked);
                        return;
                    }
                    // Baking failed (empty/malformed source): fall through to
                    // the element's own mesh resolution below.
                }
                else
                {
                    desc.Mesh = resolvedMesh;
                    Vector3 resolvedScale = Vector3.One;
                    if (TryGetWorldPose(element, out _, out _, out var resolvedWorldScale))
                        resolvedScale = resolvedWorldScale;
                    desc.MeshScale = resolvedScale;

                    var resolvedBounds = MeshBoundsSize(resolvedMesh);
                    desc.Size = new Vector3(
                        MathF.Abs(resolvedBounds.X * resolvedScale.X),
                        MathF.Abs(resolvedBounds.Y * resolvedScale.Y),
                        MathF.Abs(resolvedBounds.Z * resolvedScale.Z));
                    return;
                }
            }

            var mesh = FindColliderMesh(element);
            desc.Mesh = mesh;

            Vector3 scale = Vector3.One;
            if (TryGetWorldPose(element, out _, out _, out var worldScale))
                scale = worldScale;
            desc.MeshScale = scale;

            var bounds = MeshBoundsSize(mesh);
            desc.Size = new Vector3(
                MathF.Abs(bounds.X * scale.X),
                MathF.Abs(bounds.Y * scale.Y),
                MathF.Abs(bounds.Z * scale.Z));
        }

        /// <summary>
        /// Copies a mesh's points into the target element's local space:
        /// source-local points, through the source element's world matrix,
        /// then through the inverse of the target element's world matrix
        /// (V12 matrices compose row-vector style: local * parentWorld).
        /// A mirrored relative transform flips winding, so triangle order is
        /// swapped back to keep the Bepu-facing side outward. Returns null
        /// when the source mesh has no triangles. The result is a detached
        /// <see cref="StaticMesh"/> payload, used only for body creation.
        /// </summary>
        private static StaticMesh? BakeRelativeMesh(IMeshRenderable mesh,
            IWorldElement sourceElement, IWorldElement targetElement)
        {
            var points = mesh.MeshPoints;
            var indices = mesh.Indices;
            if (points is null || points.Length < 3 || indices is null || indices.Length < 3)
                return null;

            var relative = sourceElement.WorldTransform;
            if (Matrix4x4.Invert(targetElement.WorldTransform, out var inverseTarget))
                relative = sourceElement.WorldTransform * inverseTarget;

            var bakedPoints = new double[points.Length];
            for (int i = 0; i + 2 < points.Length; i += 3)
            {
                var p = Vector3.Transform(
                    new Vector3((float)points[i], (float)points[i + 1], (float)points[i + 2]), relative);
                bakedPoints[i] = p.X;
                bakedPoints[i + 1] = p.Y;
                bakedPoints[i + 2] = p.Z;
            }

            var bakedIndices = (uint[])indices.Clone();
            if (Determinant3x3(relative) < 0f)
            {
                for (int i = 0; i + 2 < bakedIndices.Length; i += 3)
                    (bakedIndices[i + 1], bakedIndices[i + 2]) = (bakedIndices[i + 2], bakedIndices[i + 1]);
            }

            return new StaticMesh(bakedPoints, bakedIndices);
        }

        /// <summary>Determinant of a world matrix's 3x3 basis block (the
        /// translation row does not participate). Its sign tells whether the
        /// transform mirrors space and flips triangle winding.</summary>
        private static float Determinant3x3(Matrix4x4 m) =>
            m.M11 * (m.M22 * m.M33 - m.M23 * m.M32)
            - m.M12 * (m.M21 * m.M33 - m.M23 * m.M31)
            + m.M13 * (m.M21 * m.M32 - m.M22 * m.M31);

        /// <summary>Bounds size of a mesh in its local space; 1x1x1 when it has
        /// no vertices, so the fallback size is never degenerate.</summary>
        private static Vector3 MeshBoundsSize(IMeshRenderable? mesh)
        {
            var points = mesh?.MeshPoints;
            if (points is null || points.Length < 3)
                return Vector3.One;

            double minX = double.MaxValue, minY = double.MaxValue, minZ = double.MaxValue;
            double maxX = double.MinValue, maxY = double.MinValue, maxZ = double.MinValue;
            for (int i = 0; i + 2 < points.Length; i += 3)
            {
                minX = Math.Min(minX, points[i]); maxX = Math.Max(maxX, points[i]);
                minY = Math.Min(minY, points[i + 1]); maxY = Math.Max(maxY, points[i + 1]);
                minZ = Math.Min(minZ, points[i + 2]); maxZ = Math.Max(maxZ, points[i + 2]);
            }

            return new Vector3(
                (float)Math.Max(maxX - minX, 0.001),
                (float)Math.Max(maxY - minY, 0.001),
                (float)Math.Max(maxZ - minZ, 0.001));
        }

        /// <summary>
        /// World position/rotation/scale of an element, decomposed from its
        /// composed world matrix. Falls back to the local transform when the
        /// matrix does not decompose (shear/mirror beyond TRS).
        /// </summary>
        private static bool TryGetWorldPose(IWorldElement element, out Vector3 position,
            out Quaternion rotation, out Vector3 scale)
        {
            if (Matrix4x4.Decompose(element.WorldTransform, out scale, out rotation, out position))
            {
                if (rotation == default) rotation = Quaternion.Identity;
                return true;
            }

            var lt = element.LocalTransform;
            position = lt.Position;
            rotation = lt.Rotation == default ? Quaternion.Identity : lt.Rotation;
            scale = lt.Scale == default ? Vector3.One : lt.Scale;
            return false;
        }

        /// <summary>
        /// Resolves the effective body type. Legacy scenes expressed the character
        /// controller as a kinematic body plus a LocomotionComponent; that still
        /// maps to <see cref="PhysicsBodyType.Character"/>, nested or not.
        /// </summary>
        private static PhysicsBodyType ResolveBodyType(
            PhysicsBodyComponent bodyComp, LocomotionComponent? loco,
            RigidBodyComponent? rigid)
        {
            bool legacyCharacter = loco != null;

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
