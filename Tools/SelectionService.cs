using System;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Tools;

/// <summary>
/// The shared selection used by the world editor and any gizmo or inspector
/// panel. It is a service, not a component, so the tool and the UI read the
/// same target.
/// </summary>
public sealed class SelectionService
{
    public IWorldElement? Selected { get; private set; }

    public event Action<SelectionService, IWorldElement?>? Changed;

    public void Select(IWorldElement? element)
    {
        if (ReferenceEquals(Selected, element))
            return;

        Selected = element;
        try { Changed?.Invoke(this, element); } catch { }
    }

    public void Clear() => Select(null);
}
