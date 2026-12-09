using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Tools;

/// <summary>
/// Marks an item as something a toolbelt may equip. The item keeps its
/// <c>GrabbableComponent</c> for the physical pickup; this component adds the
/// tool identity and attach point used by <see cref="ToolbeltComponent"/>.
/// </summary>
[ComponentEntry("GAMEPLAY", "Equippable", SortOrder = 18, Icon = "hand")]
public sealed class EquippableComponent : ComponentBase
{
    public string ToolId { get; set; } = "";
    public string AttachPoint { get; set; } = "RightHand";
    public bool TwoHanded { get; set; }
    public bool CanEquip { get; set; } = true;

    public override string Name => "Equippable";
    public override string Description => "Marks an item that can be equipped as a tool";

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Equippable");
        inspector.String("Tool Id", () => ToolId, v => ToolId = v);
        inspector.String("Attach Point", () => AttachPoint, v => AttachPoint = v);
        inspector.Bool("Two Handed", () => TwoHanded, v => TwoHanded = v);
        inspector.Bool("Can Equip", () => CanEquip, v => CanEquip = v);
    }
}
