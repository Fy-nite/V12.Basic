using System;
using System.Linq;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Snapping;

/// <summary>
/// Closest-face snapping. The object's support face is the one nearest the
/// surface plane; if two faces are equally close, the larger stable face wins.
/// The object keeps its current yaw unless the surface explicitly enables
/// <see cref="SnapSurfaceComponent.SnapRotation"/>.
/// </summary>
public static class SnapService
{
    public static bool TrySnap(IWorldElement item, float maxDistance = -1f)
    {
        var root = GameRoot.Instance;
        if (root == null || item == null)
            return false;

        SnapSurfaceComponent? best = null;
        float bestDistance = float.MaxValue;

        foreach (var element in root.FindElementsWithComponent<SnapSurfaceComponent>())
        {
            var surface = element.GetComponent<SnapSurfaceComponent>();
            if (surface == null)
                continue;

            float limit = maxDistance >= 0f ? maxDistance : surface.MaxDistance;
            float distance = Vector3.Distance(PositionOf(item), PositionOf(element));
            if (distance > limit)
                continue;

            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = surface;
            }
        }

        return best != null && TrySnapTo(item, best);
    }

    public static bool TrySnapTo(IWorldElement item, SnapSurfaceComponent surface)
    {
        var surfaceElement = surface.Owner;
        if (surfaceElement == null || item == null)
            return false;

        if (!TagsMatch(item, surface.FilterTags))
            return false;

        var localNormal = surface.FaceNormal;
        if (localNormal.LengthSquared() < 1e-8f)
            return false;
        localNormal = Vector3.Normalize(localNormal);

        var worldNormal = Vector3.TransformNormal(localNormal, surfaceElement.WorldTransform);
        if (worldNormal.LengthSquared() < 1e-8f)
            return false;
        worldNormal = Vector3.Normalize(worldNormal);

        float halfExtent = HalfExtentAlong(surfaceElement, localNormal);
        var planeOrigin = PositionOf(surfaceElement) + worldNormal * halfExtent;
        var itemPosition = PositionOf(item);

        // Only snap from the front side of the surface.
        if (Vector3.Dot(itemPosition - planeOrigin, worldNormal) < -0.01f)
            return false;

        Vector3 supportLocal;
        Vector3 supportNormalLocal;
        var point = item.GetComponent<SnapPointComponent>();

        if (point != null)
        {
            supportLocal = point.LocalPosition;
            supportNormalLocal = point.LocalNormal;
            if (supportNormalLocal.LengthSquared() < 1e-8f)
                supportNormalLocal = Vector3.UnitY;
            supportNormalLocal = Vector3.Normalize(supportNormalLocal);
        }
        else if (!TryFindClosestFace(item, planeOrigin, worldNormal, out supportLocal, out supportNormalLocal))
        {
            return false;
        }

        var worldPoint = Vector3.Transform(supportLocal, item.WorldTransform);
        var projected = worldPoint - worldNormal * Vector3.Dot(worldPoint - planeOrigin, worldNormal);

        // Grid basis: the two surface-local axes least aligned with the face normal.
        var axes = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ };
        var sorted = axes.OrderBy(axis => MathF.Abs(Vector3.Dot(axis, localNormal))).ToArray();

        var tangent = Vector3.TransformNormal(sorted[0], surfaceElement.WorldTransform);
        var bitangent = Vector3.TransformNormal(sorted[1], surfaceElement.WorldTransform);
        if (tangent.LengthSquared() < 1e-8f || bitangent.LengthSquared() < 1e-8f)
            return false;

        tangent = Vector3.Normalize(tangent);
        bitangent = Vector3.Normalize(bitangent);

        float u = Snap(Vector3.Dot(projected - planeOrigin, tangent), surface.GridX, surface.OffsetX);
        float v = Snap(Vector3.Dot(projected - planeOrigin, bitangent), surface.GridY, surface.OffsetY);
        var snappedPoint = planeOrigin + tangent * u + bitangent * v;

        var delta = snappedPoint - worldPoint;
        var newWorldPosition = itemPosition + delta;

        var worldRotation = item.WorldTransform.DecomposeRotation();
        bool align = point == null || point.AlignToSurface;

        if (surface.SnapRotation && align)
        {
            var supportNormalWorld = Vector3.TransformNormal(supportNormalLocal, item.WorldTransform);
            if (supportNormalWorld.LengthSquared() > 1e-8f)
            {
                supportNormalWorld = Vector3.Normalize(supportNormalWorld);
                var alignRotation = ShortestArc(supportNormalWorld, -worldNormal);
                worldRotation = Quaternion.Normalize(alignRotation * worldRotation);

                if (surface.RotationStep > 0f)
                    worldRotation = SnapYaw(worldRotation, surface.RotationStep);
            }
        }

        ApplyWorldPose(item, newWorldPosition, worldRotation);
        return true;
    }

    private static bool TryFindClosestFace(
        IWorldElement item,
        Vector3 planeOrigin,
        Vector3 planeNormal,
        out Vector3 localPoint,
        out Vector3 localNormal)
    {
        var mesh = item.GetComponent<MeshComponent>();
        float w = 1f, h = 1f, d = 1f;

        if (mesh != null && mesh.Shape != MeshShape.Custom)
        {
            w = MathF.Max(0.001f, mesh.Width);
            h = MathF.Max(0.001f, mesh.Height);
            d = MathF.Max(0.001f, mesh.Depth);
        }

        var candidates = new (Vector3 point, Vector3 normal, float distance, float area)[]
        {
            (new Vector3(w * 0.5f, 0f, 0f), Vector3.UnitX, 0f, h * d),
            (new Vector3(-w * 0.5f, 0f, 0f), -Vector3.UnitX, 0f, h * d),
            (new Vector3(0f, h * 0.5f, 0f), Vector3.UnitY, 0f, w * d),
            (new Vector3(0f, -h * 0.5f, 0f), -Vector3.UnitY, 0f, w * d),
            (new Vector3(0f, 0f, d * 0.5f), Vector3.UnitZ, 0f, w * h),
            (new Vector3(0f, 0f, -d * 0.5f), -Vector3.UnitZ, 0f, w * h),
        };

        for (int i = 0; i < candidates.Length; i++)
        {
            var worldPoint = Vector3.Transform(candidates[i].point, item.WorldTransform);
            candidates[i].distance = MathF.Abs(Vector3.Dot(worldPoint - planeOrigin, planeNormal));
        }

        float minDistance = candidates.Min(candidate => candidate.distance);
        const float tolerance = 0.05f;

        var best = candidates
            .Where(candidate => candidate.distance <= minDistance + tolerance)
            .OrderByDescending(candidate => candidate.area)
            .FirstOrDefault();

        if (best.area <= 0f)
            best = candidates.OrderBy(candidate => candidate.distance).First();

        localPoint = best.point;
        localNormal = Vector3.Normalize(best.normal);
        return true;
    }

    private static float HalfExtentAlong(IWorldElement surface, Vector3 localNormal)
    {
        var mesh = surface.GetComponent<MeshComponent>();
        if (mesh == null || mesh.Shape == MeshShape.Custom || mesh.Shape == MeshShape.Plane)
            return 0f;

        return MathF.Abs(localNormal.X) * mesh.Width * 0.5f
             + MathF.Abs(localNormal.Y) * mesh.Height * 0.5f
             + MathF.Abs(localNormal.Z) * mesh.Depth * 0.5f;
    }

    private static void ApplyWorldPose(IWorldElement item, Vector3 worldPosition, Quaternion worldRotation)
    {
        var scale = item.LocalTransform.Scale;

        if (item.Parent == null)
        {
            item.LocalTransform = new TRS(worldPosition, worldRotation, scale);
            return;
        }

        if (!Matrix4x4.Invert(item.Parent.WorldTransform, out var inverse))
        {
            item.LocalTransform = new TRS(worldPosition, worldRotation, scale);
            return;
        }

        var localPosition = Vector3.Transform(worldPosition, inverse);
        Matrix4x4.Decompose(item.Parent.WorldTransform, out _, out var parentRotation, out _);
        var localRotation = Quaternion.Normalize(Quaternion.Conjugate(parentRotation) * worldRotation);
        item.LocalTransform = new TRS(localPosition, localRotation, scale);
    }

    private static Quaternion DecomposeRotation(this Matrix4x4 matrix)
        => Matrix4x4.Decompose(matrix, out _, out var rotation, out _)
            ? rotation
            : Quaternion.Identity;

    private static Quaternion SnapYaw(Quaternion rotation, float stepDegrees)
    {
        float step = stepDegrees * (MathF.PI / 180f);
        if (step <= 0f)
            return rotation;

        var forward = Vector3.Transform(-Vector3.UnitZ, rotation);
        float yaw = MathF.Atan2(-forward.X, -forward.Z);
        float snapped = MathF.Round(yaw / step) * step;
        return Quaternion.CreateFromYawPitchRoll(snapped, 0f, 0f);
    }

    private static Quaternion ShortestArc(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);

        float dot = Vector3.Dot(from, to);
        if (dot > 0.999999f)
            return Quaternion.Identity;

        if (dot < -0.999999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.LengthSquared() < 1e-6f)
                axis = Vector3.Cross(Vector3.UnitZ, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }

        var cross = Vector3.Cross(from, to);
        return Quaternion.Normalize(new Quaternion(cross.X, cross.Y, cross.Z, 1f + dot));
    }

    private static float Snap(float value, float grid, float offset)
        => grid <= 0f ? value : MathF.Round((value - offset) / grid) * grid + offset;

    private static bool TagsMatch(IWorldElement item, string filterTags)
    {
        if (string.IsNullOrWhiteSpace(filterTags))
            return true;

        var tags = item.GetComponent<TagComponent>();
        if (tags == null)
            return false;

        foreach (string tag in filterTags.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (!tags.HasTag(tag.Trim()))
                return false;

        return true;
    }

    private static Vector3 PositionOf(IWorldElement element)
    {
        var matrix = element.WorldTransform;
        return new Vector3(matrix.M41, matrix.M42, matrix.M43);
    }
}
