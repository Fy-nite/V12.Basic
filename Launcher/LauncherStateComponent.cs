using System;
using System.Collections.Generic;
using V12.Basic.Tools;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Launcher;

public sealed class MediaSlotState
{
    public string SlotElementName { get; set; } = "";
    public string MediaId { get; set; } = "";
}

/// <summary>
/// Captures the launcher room's physical state - which media sits in which
/// socket, what is inserted, the equipped tool and the current world - and
/// restores it. The component is plain data so the host's save system can
/// serialize it.
/// <para>
/// Capture and restore are scoped to the component's owning world. A launcher
/// can stay loaded while another world is focused, and its save must not read
/// the focused world's sockets.
/// </para>
/// </summary>
[ComponentEntry("GAMEPLAY", "Launcher State", SortOrder = 27, Icon = "floppy-disk")]
public sealed class LauncherStateComponent : ComponentBase
{
    public string SaveId { get; set; } = "launcher";
    public string SavePath { get; set; } = "";
    public List<MediaSlotState> Slots { get; set; } = new();
    public string InsertedMediaId { get; set; } = "";
    public string EquippedToolId { get; set; } = "";
    public string CurrentWorld { get; set; } = "";
    public List<string> UnlockedMedia { get; set; } = new();

    public override string Name => "LauncherState";
    public override string Description => "Captures and restores the launcher room";

    public void Capture()
    {
        Slots.Clear();

        var world = ResolveWorld();
        if (world == null)
            return;

        foreach (var element in All<SocketComponent>(world))
        {
            var socket = element.GetComponent<SocketComponent>();
            var media = socket?.Occupant?.GetComponent<MediaItemComponent>();
            if (socket?.Occupant == null || media == null || string.IsNullOrWhiteSpace(media.MediaId))
                continue;

            Slots.Add(new MediaSlotState
            {
                SlotElementName = element.Name ?? "",
                MediaId = media.MediaId,
            });
        }

        InsertedMediaId = "";
        foreach (var element in All<ComputerComponent>(world))
        {
            var media = element.GetComponent<ComputerComponent>()
                ?.InsertedMedia?.GetComponent<MediaItemComponent>();
            if (media != null)
            {
                InsertedMediaId = media.MediaId;
                break;
            }
        }

        EquippedToolId = "";
        foreach (var element in All<ToolbeltComponent>(world))
        {
            var tool = element.GetComponent<ToolbeltComponent>()?.ToolComponent;
            if (tool != null && !string.IsNullOrWhiteSpace(tool.ToolId))
            {
                EquippedToolId = tool.ToolId;
                break;
            }
        }

        CurrentWorld = world.WorldName;

        foreach (var element in All<CodexComponent>(world))
        {
            var codex = element.GetComponent<CodexComponent>();
            if (codex == null)
                continue;

            UnlockedMedia = new List<string>(codex.ExportUnlocked());
            break;
        }
    }

    public void Restore()
    {
        var world = ResolveWorld();
        if (world == null)
            return;

        var mediaById = new Dictionary<string, IWorldElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var element in All<MediaItemComponent>(world))
        {
            var media = element.GetComponent<MediaItemComponent>();
            if (media != null && !string.IsNullOrWhiteSpace(media.MediaId))
                mediaById[media.MediaId] = element;
        }

        var sockets = new List<SocketComponent>();
        foreach (var element in All<SocketComponent>(world))
        {
            var socket = element.GetComponent<SocketComponent>();
            if (socket != null)
                sockets.Add(socket);
        }

        foreach (var socket in sockets)
            socket.TryEject();

        foreach (var slot in Slots)
        {
            if (string.IsNullOrWhiteSpace(slot.SlotElementName) || string.IsNullOrWhiteSpace(slot.MediaId))
                continue;

            var element = FindByName(world, slot.SlotElementName);
            var socket = element?.GetComponent<SocketComponent>();
            if (socket != null && mediaById.TryGetValue(slot.MediaId, out var media))
                socket.TryInsert(media);
        }

        foreach (var element in All<CodexComponent>(world))
        {
            element.GetComponent<CodexComponent>()?.ImportUnlocked(UnlockedMedia);
            break;
        }

        if (string.IsNullOrWhiteSpace(EquippedToolId))
            return;

        foreach (var element in All<ToolbeltComponent>(world))
        {
            var belt = element.GetComponent<ToolbeltComponent>();
            if (belt == null)
                continue;

            foreach (var item in All<EquippableComponent>(world))
            {
                var equippable = item.GetComponent<EquippableComponent>();
                if (equippable == null)
                    continue;

                var definition = item.GetComponent<ToolDefinitionComponent>();
                string id = definition?.ToolId ?? equippable.ToolId;
                if (!string.Equals(id, EquippedToolId, StringComparison.OrdinalIgnoreCase))
                    continue;

                belt.EquipFrom(item);
                return;
            }
        }
    }

    public bool SaveToFile(string path) => LauncherPersistence.Save(this, path);

    public bool LoadFromFile(string path) => LauncherPersistence.Load(this, path);

    public bool Save() => SaveToFile(SavePath);

    public bool Load() => LoadFromFile(SavePath);

    private World? ResolveWorld()
    {
        var root = GameRoot.Instance;
        return root?.FindOwningWorld(Owner) ?? root?.SelectedWorld;
    }

    private static IEnumerable<IWorldElement> All<T>(World world) where T : IComponent
    {
        foreach (var root in world.Root)
        {
            foreach (var element in All<T>(root))
                yield return element;
        }
    }

    private static IEnumerable<IWorldElement> All<T>(IWorldElement element) where T : IComponent
    {
        if (element.GetComponent<T>() is { })
            yield return element;

        foreach (var child in element.Children)
        {
            foreach (var found in All<T>(child))
                yield return found;
        }
    }

    private static IWorldElement? FindByName(World world, string name)
    {
        foreach (var root in world.Root)
        {
            if (string.Equals(root.Name, name, StringComparison.Ordinal))
                return root;

            var found = root.FindChildByNameRecursive(name);
            if (found != null)
                return found;
        }

        return null;
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Launcher State");
        inspector.String("Save Id", () => SaveId, v => SaveId = v);
        inspector.String("Save Path", () => SavePath, v => SavePath = v);
        inspector.ReadOnly("Slots", Slots.Count);
        inspector.ReadOnly("Inserted Media", InsertedMediaId);
        inspector.ReadOnly("Equipped Tool", EquippedToolId);
        inspector.ReadOnly("Current World", CurrentWorld);
        inspector.ReadOnly("Unlocked", UnlockedMedia.Count);
        inspector.Button("Capture", Capture);
        inspector.Button("Restore", Restore);
        inspector.Button("Save", () => { Save(); });
        inspector.Button("Load", () => { Load(); });
    }
}
