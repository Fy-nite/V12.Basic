using System;
using System.Collections.Generic;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Tools;

/// <summary>
/// Ordered tools and the one currently equipped. Populate it from code with
/// <see cref="Add"/>, or call <see cref="EquipFrom"/> on a grabbable item that
/// carries an <see cref="EquippableComponent"/> and a
/// <see cref="ToolDefinitionComponent"/>.
/// </summary>
[ComponentEntry("GAMEPLAY", "Toolbelt", SortOrder = 19, Icon = "toolbox", SingleInstance = true)]
public sealed class ToolbeltComponent : ComponentBase
{
    private readonly List<ITool> _tools = new();
    private ToolComponent? _toolComponent;

    public IReadOnlyList<ITool> Tools => _tools;
    public int EquippedIndex { get; private set; } = -1;
    public ITool? Equipped =>
        EquippedIndex >= 0 && EquippedIndex < _tools.Count ? _tools[EquippedIndex] : null;

    public ToolComponent? ToolComponent => _toolComponent;

    public event Action<ToolbeltComponent, ITool?>? EquippedChanged;

    public override string Name => "Toolbelt";
    public override string Description => "Ordered tools and the active one";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _toolComponent = worldElement.GetComponent<ToolComponent>()
            ?? worldElement.FindChildByNameRecursive("Tool")?.GetComponent<ToolComponent>();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        Unequip();
        _toolComponent = null;
        base.OnDetach(worldElement);
    }

    public void Add(ITool tool)
    {
        if (tool == null)
            return;

        _tools.Add(tool);
    }

    public bool Remove(ITool tool)
    {
        int index = _tools.IndexOf(tool);
        if (index < 0)
            return false;

        bool wasEquipped = index == EquippedIndex;
        _tools.RemoveAt(index);

        if (wasEquipped)
            Unequip();
        else if (EquippedIndex > index)
            EquippedIndex--;

        return true;
    }

    public void Clear()
    {
        Unequip();
        _tools.Clear();
    }

    public void Equip(int index)
    {
        if (_tools.Count == 0)
        {
            Unequip();
            return;
        }

        int wrapped = ((index % _tools.Count) + _tools.Count) % _tools.Count;
        if (wrapped == EquippedIndex && ReferenceEquals(_toolComponent?.Tool, _tools[wrapped]))
            return;

        EquippedIndex = wrapped;
        _toolComponent?.SetTool(_tools[wrapped]);
        try { EquippedChanged?.Invoke(this, _tools[wrapped]); } catch { }
    }

    public void Next()
        => Equip(EquippedIndex < 0 ? 0 : EquippedIndex + 1);

    public void Previous()
        => Equip(EquippedIndex < 0 ? _tools.Count - 1 : EquippedIndex - 1);

    public void Unequip()
    {
        if (EquippedIndex < 0 && _toolComponent?.Tool == null)
            return;

        EquippedIndex = -1;
        _toolComponent?.SetTool(null);
        try { EquippedChanged?.Invoke(this, null); } catch { }
    }

    /// <summary>
    /// Build and equip the tool described by an item. Returns false when the
    /// item is not equippable or no factory is registered for its id.
    /// </summary>
    public bool EquipFrom(IWorldElement item)
    {
        if (item == null)
            return false;

        var equippable = item.GetComponent<EquippableComponent>();
        if (equippable == null || !equippable.CanEquip)
            return false;

        var definition = item.GetComponent<ToolDefinitionComponent>();
        string id = definition != null && !string.IsNullOrWhiteSpace(definition.ToolId)
            ? definition.ToolId
            : equippable.ToolId;

        if (string.IsNullOrWhiteSpace(id))
            return false;

        var factory = GameRoot.Instance?.Registry.Get<ToolFactory>();
        var tool = factory?.Create(id);
        if (tool == null)
            return false;

        Add(tool);
        Equip(_tools.Count - 1);
        return true;
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Toolbelt");
        inspector.ReadOnly("Tools", _tools.Count);
        inspector.ReadOnly("Equipped Index", EquippedIndex);
        inspector.ReadOnly("Equipped", Equipped?.Name ?? "(none)");
        inspector.Button("Next", Next);
        inspector.Button("Previous", Previous);
        inspector.Button("Unequip", Unequip);
    }
}
