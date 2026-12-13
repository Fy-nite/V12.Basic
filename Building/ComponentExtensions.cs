using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Building
{
    /// <summary>
    /// Shorthands for attaching the standard components to an element. Each returns the
    /// created component so calls can chain, e.g.
    /// <c>element.AddCollider(MeshShape.Box).Width = 2f;</c>.
    /// </summary>
    public static class ElementExtensions
    {
        /// <summary>Returns the existing component of type <typeparamref name="T"/> or adds a new one.</summary>
        public static T GetOrAdd<T>(this IWorldElement element) where T : ComponentBase, new()
        {
            var existing = element.GetComponent<T>();
            if (existing != null) return existing;
            var created = new T();
            element.AddComponent(created);
            return created;
        }

        /// <summary>Returns a view over the element's own transform, or null.
        /// Non-generic so Contract scripts can call it across assembly-link
        /// (generic methods don't cross the v1 boundary).</summary>
        public static TransformHandle? GetTransform(this IWorldElement element)
            => element == null ? null : new TransformHandle(element);

        /// <summary>Returns a view over the element's own transform. No component
        /// is created: the pose lives on <see cref="IWorldElement.LocalTransform"/>.
        /// Non-generic so Contract scripts can call it across assembly-link:
        /// <c>this.Owner.GetOrAddTransform().RY = ...</c>.</summary>
        public static TransformHandle GetOrAddTransform(this IWorldElement element)
            => new(element);

        /// <summary>Returns the element's <see cref="MeshComponent"/>, or null (non-generic, script-callable).</summary>
        public static MeshComponent? GetMesh(this IWorldElement element)
            => element.GetComponent<MeshComponent>();

        /// <summary>Returns the element's <see cref="ColliderComponent"/>, or null (non-generic, script-callable).</summary>
        public static ColliderComponent? GetCollider(this IWorldElement element)
            => element.GetComponent<ColliderComponent>();

        /// <summary>Adds a <see cref="MeshComponent"/> and its matching <see cref="MeshRendererComponent"/>.</summary>
        public static MeshComponent AddMesh(this IWorldElement element, MeshShape shape, float width = 1f, float height = 1f, float depth = 1f)
        {
            var mesh = new MeshComponent(shape, width, height, depth);
            element.AddComponent(mesh);
            element.AddComponent(new MeshRendererComponent { Mesh = mesh });
            return mesh;
        }

        public static ColliderComponent AddCollider(this IWorldElement element, MeshShape shape, float width = 1f, float height = 1f, float depth = 1f, bool isTrigger = false)
        {
            var collider = new ColliderComponent(shape, width, height, depth, isTrigger);
            element.AddComponent(collider);
            return collider;
        }

        /// <summary>
        /// Adds a mesh collider (<see cref="MeshShape.Custom"/>): the body is built
        /// from the triangles of the mesh already on this element — a
        /// <see cref="StaticMesh"/> model part, a custom <see cref="MeshComponent"/>,
        /// or any other <see cref="IMeshRenderable"/> — at the element's world scale.
        /// The collider's size is set from the mesh bounds (used only for inertia
        /// and as the fallback when the mesh has no triangles). Pair it with
        /// <see cref="AddPhysics"/>; for a whole imported model use
        /// <see cref="AddMeshColliders(IWorldElement, PhysicsBodyType, bool)"/>.
        /// Mesh colliders suit static level geometry; dynamic mesh bodies work
        /// but cost far more per contact than a primitive.
        /// </summary>
        public static ColliderComponent AddMeshCollider(this IWorldElement element, bool isTrigger = false)
        {
            var bounds = MeshBounds(element);
            var collider = ColliderComponent.ForMesh(bounds.X, bounds.Y, bounds.Z, isTrigger);
            element.AddComponent(collider);
            return collider;
        }

        /// <summary>
        /// Adds a <see cref="MeshColliderComponent"/>: the physics body (add one
        /// with <see cref="AddPhysics"/>) is built from the first mesh found on
        /// this element, or, with <paramref name="includeDescendants"/>, the
        /// first mesh below it — so putting this on an imported model's root
        /// collides with its first part mesh, correctly placed. For a model
        /// where every part must collide, use
        /// <see cref="AddMeshColliders(IWorldElement, PhysicsBodyType, bool)"/>
        /// instead, or put a mesh collider component on each part.
        /// </summary>
        public static MeshColliderComponent AddMeshColliderComponent(this IWorldElement element, bool isTrigger = false, bool includeDescendants = true)
        {
            var meshCollider = new MeshColliderComponent(isTrigger, includeDescendants);
            element.AddComponent(meshCollider);
            return meshCollider;
        }

        /// <summary>
        /// Adds mesh colliders to a whole model tree: every element in this
        /// subtree that carries mesh triangles (imported model parts included)
        /// gets a mesh collider if it does not already have one, and a physics
        /// body of <paramref name="bodyType"/> if it does not already have one.
        /// Returns how many elements received a collider. The default
        /// <see cref="PhysicsBodyType.Static"/> is the level-geometry case:
        /// walls, ramps and props from a model that other bodies land on.
        /// </summary>
        public static int AddMeshColliders(this IWorldElement root, PhysicsBodyType bodyType = PhysicsBodyType.Static, bool isTrigger = false)
        {
            ArgumentNullException.ThrowIfNull(root);
            int added = 0;
            foreach (var element in EnumerateSelfAndDescendants(root))
            {
                if (!HasMeshTriangles(element))
                    continue;

                if (element.GetComponent<ColliderComponent>() == null)
                {
                    element.AddMeshCollider(isTrigger);
                    added++;
                }

                if (element.GetComponent<PhysicsBodyComponent>() == null)
                    element.AddPhysics(bodyType);
            }
            return added;
        }

        private static IEnumerable<IWorldElement> EnumerateSelfAndDescendants(IWorldElement element)
        {
            yield return element;
            foreach (var child in element.Children)
                foreach (var descendant in EnumerateSelfAndDescendants(child))
                    yield return descendant;
        }

        /// <summary>True when the element carries a mesh with at least one
        /// triangle the backend could build a collider from.</summary>
        private static bool HasMeshTriangles(IWorldElement element)
        {
            var mesh = element.GetComponent<IMeshRenderable>();
            return mesh != null
                && mesh.MeshPoints is { Length: >= 3 } points
                && mesh.Indices is { Length: >= 3 } indices
                && points.Length >= 3;
        }

        /// <summary>Bounds size of the element's mesh, or 1x1x1 when it has none.</summary>
        private static Vector3 MeshBounds(IWorldElement element)
        {
            var mesh = element.GetComponent<IMeshRenderable>();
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
        /// Adds a physics body. <paramref name="kinematic"/> = true for static/level geometry,
        /// false for dynamic bodies that gravity and forces act on.
        /// </summary>
        public static PhysicsBodyComponent AddPhysics(this IWorldElement element, bool kinematic = false, float gravityScale = 1f)
            => AddPhysics(element, kinematic ? PhysicsBodyType.Kinematic : PhysicsBodyType.Dynamic, gravityScale);

        /// <summary>
        /// Adds a physics body with an explicit <see cref="PhysicsBodyType"/>. Use
        /// <see cref="PhysicsBodyType.Character"/> for a move-and-slide controller,
        /// then drive it by setting <see cref="PhysicsBodyComponent.LinearVelocity"/>
        /// or calling <see cref="PhysicsBodyComponent.AddForce"/> from game code.
        /// </summary>
        public static PhysicsBodyComponent AddPhysics(this IWorldElement element, PhysicsBodyType type, float gravityScale = 1f)
        {
            var body = new PhysicsBodyComponent { BodyType = type, GravityScale = gravityScale };
            element.AddComponent(body);
            return body;
        }

        public static MaterialComponent AddMaterial(this IWorldElement element, float r = 1f, float g = 1f, float b = 1f, float a = 1f, float metallic = 0f, float roughness = 0.5f)
        {
            var material = new MaterialComponent(r, g, b, a, metallic, roughness);
            element.AddComponent(material);
            return material;
        }

        public static PointLightComponent AddPointLight(this IWorldElement element, float r = 1f, float g = 1f, float b = 1f, float range = 10f, float energy = 1f)
        {
            var light = new PointLightComponent(r, g, b, range, energy);
            element.AddComponent(light);
            return light;
        }

        public static SpotLightComponent AddSpotLight(this IWorldElement element, float r = 1f, float g = 1f, float b = 1f, float range = 15f, float energy = 1f, float angle = 45f, float softness = 0.5f)
        {
            var light = new SpotLightComponent(r, g, b, range, energy, angle, softness);
            element.AddComponent(light);
            return light;
        }

        public static GenericLightComponent AddDirectionalLight(this IWorldElement element, float r = 1f, float g = 1f, float b = 1f, float energy = 1f)
        {
            var light = new GenericLightComponent(r, g, b, energy) { Type = LightType.Directional };
            element.AddComponent(light);
            return light;
        }

        /// <summary>Adds a tag marker (<see cref="TagComponent"/>) with one or more tags.</summary>
        public static TagComponent AddTags(this IWorldElement element, params string[] tags)
        {
            var tag = new TagComponent(tags);
            element.AddComponent(tag);
            return tag;
        }

        /// <summary>
        /// Sets position and optional rotation in degrees on the element's own
        /// <see cref="IWorldElement.LocalTransform"/>. No TransformComponent is
        /// created or kept in sync because there is only one pose now.
        /// </summary>
        public static TransformHandle SetTransform(this IWorldElement element, Vector3 position, Vector3? rotationDegrees = null)
        {
            const float deg2rad = MathF.PI / 180f;
            var rotation = rotationDegrees ?? Vector3.Zero;

            var quaternion = Quaternion.CreateFromYawPitchRoll(
                rotation.Y * deg2rad,
                rotation.X * deg2rad,
                rotation.Z * deg2rad);

            element.LocalTransform = new TRS
            {
                Position = position,
                Rotation = quaternion,
                Scale = element.LocalTransform.Scale,
            };
            return new TransformHandle(element);
        }

        public static TransformHandle SetPosition(this IWorldElement element, float x, float y, float z)
            => element.SetTransform(new Vector3(x, y, z));

        public static TransformHandle SetRotation(this IWorldElement element, float xDegrees, float yDegrees, float zDegrees)
            => element.SetTransform(element.LocalTransform.Position, new Vector3(xDegrees, yDegrees, zDegrees));

        /// <summary>
        /// Adds a raycast-interactive <see cref="ButtonComponent"/>. Give the element a collider
        /// and a (kinematic) physics body so the aim ray can hit it.
        /// </summary>
        public static ButtonComponent AddButton(this IWorldElement element, string label = "Button", Action? onPressed = null)
        {
            var button = new ButtonComponent { Label = label, OnPressed = onPressed };
            element.AddComponent(button);
            return button;
        }

        /// <summary>
        /// Kept for source compatibility with old scene-loading code. Elements now
        /// own their pose directly, so there is no TransformComponent to copy back.
        /// </summary>
        [Obsolete("Elements own their pose in LocalTransform. This method is a no-op.")]
        public static void SyncLocalTransforms(this World world)
        {
        }
    }
}
