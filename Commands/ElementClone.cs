using System;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;

namespace V12.Basic.Commands;

/// <summary>
/// Deep-copies an element subtree through the engine's element DTO. Every node
/// gets a fresh element id and uid; components are reconstructed from their
/// serialized payload and re-attached in the same order as a world snapshot.
/// </summary>
public static class ElementClone
{
    public static IWorldElement? Clone(IWorldElement source)
    {
        if (source == null || NonPersistentComponent.IsTransient(source))
            return null;

        var dto = AncientCompressor.CompressElement(source);
        return dto == null ? null : Build(dto);
    }

    private static IWorldElement Build(ElementSyncDTO dto)
    {
        var element = new Element(dto.Name, dto.Description)
        {
            Uid = Guid.NewGuid(),
            LocalTransform = new TRS(dto.Position, dto.Rotation, dto.Scale),
        };

        if (dto.Components != null)
        {
            foreach (var componentDto in dto.Components)
            {
                var component = AncientCompressor.DecompressComponent(componentDto);
                if (component != null)
                    element.Components.Add(component);
            }
        }

        if (dto.Children != null)
        {
            foreach (var childDto in dto.Children)
            {
                var child = Build(childDto);
                element.AddChild(child);
            }
        }

        foreach (var component in element.Components)
        {
            try { component.OnAttach(element); } catch { }
        }

        return element;
    }
}
