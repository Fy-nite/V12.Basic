using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Snapping;

/// <summary>
/// Optional explicit support point on an object. Without it, the snap service
/// picks the object's closest face automatically, which is what makes a hammer
/// stand on its handle end or sit upside-down on its head.
/// </summary>
[ComponentEntry("GAMEPLAY", "Snap Point", SortOrder = 26, Icon = "location-crosshairs")]
public sealed class SnapPointComponent : ComponentBase
{
    public Vector3 LocalPosition { get; set; }
    public Vector3 LocalNormal { get; set; } = Vector3.UnitY;
    public bool AlignToSurface { get; set; } = true;
    public string FilterTags { get; set; } = "";

    public override string Name => "SnapPoint";
    public override string Description => "Explicit support point for a snap surface";

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Snap Point");
        inspector.ReadOnly("Local Position", LocalPosition);
        inspector.ReadOnly("Local Normal", LocalNormal);
        inspector.Bool("Align To Surface", () => AlignToSurface, v => AlignToSurface = v);
        inspector.String("Filter Tags", () => FilterTags, v => FilterTags = v);
    }
}
