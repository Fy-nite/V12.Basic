using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Variables;

/// <summary>
/// A scoped namespace for <see cref="IDynamicVariableProvider"/> values. The
/// space only searches its own element and descendants, so a media item is
/// readable inside a drive and invisible on the shelf. There is no global
/// fallback: that is the safety property that keeps packs from reading values
/// outside their own scope.
/// </summary>
[ComponentEntry("GAMEPLAY", "Dynamic Variable Space", SortOrder = 21, Icon = "layer-group")]
public sealed class DynamicVariableSpaceComponent : ComponentBase
{
    /// <summary>Display name for the space.</summary>
    public string SpaceName { get; set; } = "Space";

    /// <summary>Lookup prefix, for example <c>media</c> in <c>media/pak</c>.</summary>
    public string Namespace { get; set; } = "";

    public bool SearchChildren { get; set; } = true;
    public bool IncludeSelf { get; set; } = true;

    public event Action<DynamicVariableSpaceComponent, string>? Changed;

    public override string Name => "DynamicVariableSpace";
    public override string Description => "Scoped namespace for dynamic variables";

    public string EffectiveNamespace =>
        string.IsNullOrWhiteSpace(Namespace) ? SpaceName : Namespace;

    /// <summary>
    /// Resolve a value. Accepts either the local name (<c>pak</c>) or the
    /// qualified name (<c>media/pak</c>). A different namespace returns false.
    /// </summary>
    public bool TryGet(string name, out DynamicValue value)
    {
        value = DynamicValue.None;

        if (Owner == null || string.IsNullOrWhiteSpace(name))
            return false;

        if (!TryNormalise(name, out string localName))
            return false;

        if (IncludeSelf && TryElement(Owner, localName, out value))
            return true;

        if (!SearchChildren)
            return false;

        return TryChildren(Owner, localName, out value);
    }

    /// <summary>Convenience for a string value, the common media case.</summary>
    public bool TryGetString(string name, out string value)
    {
        if (TryGet(name, out var dynamicValue) && dynamicValue.TryGetString(out value))
            return true;

        value = string.Empty;
        return false;
    }

    /// <summary>
    /// Write a value into the first matching provider in this space. The
    /// provider's owner must be simulated locally; a remote-owned element
    /// rejects the write even when the name resolves.
    /// </summary>
    public bool TrySet(string name, DynamicValue value)
    {
        if (Owner == null || string.IsNullOrWhiteSpace(name))
            return false;

        if (!TryNormalise(name, out string localName))
            return false;

        if (IncludeSelf && TrySetElement(Owner, localName, value))
        {
            RaiseChanged();
            return true;
        }

        if (!SearchChildren)
            return false;

        if (TrySetChildren(Owner, localName, value))
        {
            RaiseChanged();
            return true;
        }

        return false;
    }

    public bool TrySetString(string name, string value)
        => TrySet(name, DynamicValue.FromString(value));

    public bool TrySetFloat(string name, float value)
        => TrySet(name, DynamicValue.FromFloat(value));

    public bool TrySetInt(string name, int value)
        => TrySet(name, DynamicValue.FromInt(value));

    public bool TrySetBool(string name, bool value)
        => TrySet(name, DynamicValue.FromBool(value));

    public bool TrySetVector(string name, Vector3 value)
        => TrySet(name, DynamicValue.FromVector(value));

    /// <summary>Notify listeners that the provider set or a value changed.</summary>
    public void Refresh() => RaiseChanged();

    private void RaiseChanged()
    {
        try { Changed?.Invoke(this, EffectiveNamespace); } catch { }
    }

    private bool TryNormalise(string name, out string localName)
    {
        int slash = name.IndexOf('/');
        if (slash < 0)
        {
            localName = name;
            return true;
        }

        string prefix = name[..slash];
        if (!string.Equals(prefix, EffectiveNamespace, StringComparison.OrdinalIgnoreCase))
        {
            localName = string.Empty;
            return false;
        }

        localName = name[(slash + 1)..];
        return !string.IsNullOrWhiteSpace(localName);
    }

    private static bool TryElement(IWorldElement element, string name, out DynamicValue value)
    {
        foreach (var component in element.Components)
        {
            if (component is IDynamicVariableProvider provider
                && provider.TryGetVariable(name, out value)
                && value.Type != DynamicValueType.None)
            {
                return true;
            }
        }

        value = DynamicValue.None;
        return false;
    }

    private static bool TryChildren(IWorldElement parent, string name, out DynamicValue value)
    {
        foreach (var child in parent.Children)
        {
            if (TryElement(child, name, out value))
                return true;

            if (TryChildren(child, name, out value))
                return true;
        }

        value = DynamicValue.None;
        return false;
    }

    private static bool TrySetElement(IWorldElement element, string name, DynamicValue value)
    {
        foreach (var component in element.Components)
        {
            if (component is not IDynamicVariableProvider provider)
                continue;

            if (!provider.TryGetVariable(name, out _))
                continue;

            if (!CanWrite(element))
                return false;

            return provider.TrySetVariable(name, value);
        }

        return false;
    }

    private static bool TrySetChildren(IWorldElement parent, string name, DynamicValue value)
    {
        foreach (var child in parent.Children)
        {
            if (TrySetElement(child, name, value))
                return true;

            if (TrySetChildren(child, name, value))
                return true;
        }

        return false;
    }

    private static bool CanWrite(IWorldElement element)
    {
        var root = GameRoot.Instance;
        if (root == null)
            return true;

        var world = root.FindOwningWorld(element);
        if (world == null)
            return true;

        var session = root.FindWorldSession(world);
        return session == null || session.IsSimulatedLocally(element);
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Dynamic Variable Space");
        inspector.String("Space Name", () => SpaceName, v => SpaceName = v);
        inspector.String("Namespace", () => Namespace, v => Namespace = v);
        inspector.Bool("Search Children", () => SearchChildren, v => SearchChildren = v);
        inspector.Bool("Include Self", () => IncludeSelf, v => IncludeSelf = v);
        inspector.Button("Refresh", Refresh);
    }
}
