using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Snapping;

/// <summary>
/// A face that objects snap to on an X/Y grid. The surface is the element's
/// mesh face selected by <see cref="FaceNormal"/>; a desk uses the top face, a
/// print wall uses the front face.
/// </summary>
[ComponentEntry("GAMEPLAY", "Snap Surface", SortOrder = 27, Icon = "border-all")]
public sealed class SnapSurfaceComponent : ComponentBase
{
    public string SurfaceMeshName { get; set; } = "Mesh";
    public Vector3 FaceNormal { get; set; } = Vector3.UnitY;

    public float GridX { get; set; } = 0.25f;
    public float GridY { get; set; } = 0.25f;
    public float OffsetX { get; set; }
    public float OffsetY { get; set; }

    /// <summary>Prefer the largest stable face when two faces are equally close.</summary>
    public bool PreferLargestFace { get; set; } = true;

    /// <summary>Align the chosen face to the surface. Off by default: the
    /// object keeps its current yaw and only its support point moves.</summary>
    public bool SnapRotation { get; set; }
    public float RotationStep { get; set; } = 45f;

    public float MaxDistance { get; set; } = 0.4f;
    public string FilterTags { get; set; } = "";

    public override string Name => "Snap Surface";
    public override string Description => "A face that objects snap to on a grid";

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Snap Surface");
        inspector.String("Surface Mesh", () => SurfaceMeshName, v => SurfaceMeshName = v);
        inspector.ReadOnly("Face Normal", FaceNormal);
        inspector.Float("Grid X", () => GridX, v => GridX = v);
        inspector.Float("Grid Y", () => GridY, v => GridY = v);
        inspector.Float("Offset X", () => OffsetX, v => OffsetX = v);
        inspector.Float("Offset Y", () => OffsetY, v => OffsetY = v);
        inspector.Bool("Prefer Largest Face", () => PreferLargestFace, v => PreferLargestFace = v);
        inspector.Bool("Snap Rotation", () => SnapRotation, v => SnapRotation = v);
        inspector.Float("Rotation Step", () => RotationStep, v => RotationStep = v);
        inspector.Float("Max Distance", () => MaxDistance, v => MaxDistance = v);
        inspector.String("Filter Tags", () => FilterTags, v => FilterTags = v);
    }
}
