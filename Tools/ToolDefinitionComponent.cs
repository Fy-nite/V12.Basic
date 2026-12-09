using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Tools;

/// <summary>
/// Authoring metadata for an equippable tool item. The behaviour itself is an
/// <see cref="ITool"/> built by a <see cref="ToolFactory"/>; this component is
/// what the item and the toolbelt read.
/// </summary>
[ComponentEntry("GAMEPLAY", "Tool Definition", SortOrder = 15, Icon = "screwdriver-wrench")]
public sealed class ToolDefinitionComponent : ComponentBase
{
    public string ToolId { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string Icon { get; set; } = "";
    public string DescriptionText { get; set; } = "";

    /// <summary>Comma-separated mode names, for example "select,move,spawn,inspect".</summary>
    public string Modes { get; set; } = "";

    public bool CanEdit { get; set; }
    public bool CanSpawn { get; set; }
    public bool CanInspect { get; set; }

    public override string Name => "ToolDefinition";
    public override string Description => "Metadata for an equippable tool";

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Tool Definition");
        inspector.String("Tool Id", () => ToolId, v => ToolId = v);
        inspector.String("Display Name", () => DisplayName, v => DisplayName = v);
        inspector.String("Icon", () => Icon, v => Icon = v);
        inspector.String("Description", () => DescriptionText, v => DescriptionText = v);
        inspector.String("Modes", () => Modes, v => Modes = v);
        inspector.Bool("Can Edit", () => CanEdit, v => CanEdit = v);
        inspector.Bool("Can Spawn", () => CanSpawn, v => CanSpawn = v);
        inspector.Bool("Can Inspect", () => CanInspect, v => CanInspect = v);
    }
}
