using V12.Core.Diagnostics;

namespace V12.Core.Systems
{


using System;
using Serilog;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces;
using V12.Core.NetworkCable;
using V12.Core.Networking;
using V12.WorldML;

/// <summary>
/// Handles WorldSync, WorldArchive, and WorldUpdate network messages,
/// including world tree ID synchronisation and incremental component updates.
/// </summary>
public class WorldSyncHandler
{
    private readonly GameRoot _root;
    private static Serilog.ILogger Log => GameRoot.Log;

    /// <summary>
    /// Archive-loaded world from a WorldArchive message. Used by WorldSync to
    /// provide full mesh data instead of relying on BSON serialization.
    /// </summary>
    private World _loadedArchiveWorld;

    public WorldSyncHandler(GameRoot root)
    {
        _root = root;
    }

    // ── WorldSync ───────────────────────────────────────────────────

    public void HandleWorldSync(MessageDTO message, bool debugMode)
    {
        using var _zone = V12Profiler.BeginZone("Basic.WorldSync.HandleWorldSync", V12Profiler.Colors.Runtime);

        var received = AncientCompressor.Decompress<World>(message.Message);

        // Preserve the local world by naming the server world differently
        var serverWorldName = $"Server_{received.WorldName}";

        // Remove old physics body references from the previous server world
        if (_root.SelectedWorld != null)
        {
            foreach (var el in _root.SelectedWorld.Root)
            {
                var pbc = el.GetComponent<PhysicsBodyComponent>();
                if (pbc != null) pbc.Body = null;
            }
        }

        World worldToUse;
        if (_loadedArchiveWorld != null)
        {
            _loadedArchiveWorld.WorldName = serverWorldName;
            SyncElementIds(received, _loadedArchiveWorld);
            worldToUse = _loadedArchiveWorld;
            Log.Information($"[Network] WorldSync: using locally-loaded archive world with synced IDs");
        }
        else
        {
            received.WorldName = serverWorldName;
            worldToUse = received;
            Log.Information($"[Network] WorldSync: using BSON world (no local archive available)");
        }

        // Keep the host's stable world id so later deltas and updates can be
        // scoped to this world instead of relying on a global element-id scan.
        if (received.Id != Guid.Empty)
            worldToUse.Id = received.Id;

        // Find and untrack the old server world so DirtyTracker subscriptions
        // don't leak when we replace the element tree.
        var oldServerWorld = _root.Worlds.Find(w => w.WorldName == serverWorldName);
        var dt = _root.Registry.Get<DirtyTracker>("DirtyTracker");
        if (oldServerWorld != null)
            dt?.UntrackWorld(oldServerWorld);

        World selected;
        if (oldServerWorld != null)
        {
            // Preserve live-only members (delegates, BSON-ignored handles):
            // deserialized replacements carry null/defaults for these since
            // code can't cross the wire — without this every sync wipes
            // ButtonComponent.OnPressed on the replaced world.
            var liveRefs = CollectLiveMembers(oldServerWorld);
            var localOnly = new List<PreservedLocal>();
            foreach (var rootEl in oldServerWorld.Root.ToArray())
                CollectLocalOnly(rootEl, new List<string>(), localOnly);

            // Detach preserved local-only subtrees before tearing down the
            // discarded old tree; they are re-attached after the replace.
            foreach (var preserved in localOnly)
            {
                if (preserved.Element.Parent != null)
                    preserved.Element.Parent.RemoveChild(preserved.Element);
                else
                    oldServerWorld.RemoveElement(preserved.Element);
            }

            oldServerWorld.DetachAll();
            oldServerWorld.ReplaceFrom(worldToUse);
            selected = oldServerWorld;

            foreach (var preserved in localOnly)
            {
                var parent = ResolveLocalOnlyParent(selected, preserved.ParentPath);
                if (parent != null)
                    parent.AddChild(preserved.Element);
                else
                    selected.AddElement(preserved.Element);
            }

            RestoreLiveMembers(selected, liveRefs);
        }
        else
        {
            _root.Worlds.Add(worldToUse);
            selected = worldToUse;
        }
        _root.SelectWorld(selected);

        // Track the new world's elements for dirty-change propagation
        dt?.TrackWorld(selected);

        // Everything in the server world is host-owned: clients must not simulate
        // these bodies locally (they become kinematic followers driven by the host).
        foreach (var el in selected.Root)
            MarkReplicatedRecursive(el);

        Log.Information($"[Network] WorldSync applied as '{serverWorldName}' ({selected.Root.Count} root elements). PersistentWorld (Player) untouched.");
    }

    /// <summary>
    /// Snapshot of live-only component members (delegates, BSON-ignored handles)
    /// keyed by element id. Deserialized replacements carry null/defaults for
    /// these since code can't cross the wire.
    /// </summary>
    private sealed class LiveMember
    {
        public string CompType = "";
        public string PropName = "";
        public object? Value;
    }

    private sealed class PreservedLocal
    {
        public IWorldElement Element { get; }
        public string[] ParentPath { get; }

        public PreservedLocal(IWorldElement element, string[] parentPath)
        {
            Element = element;
            ParentPath = parentPath;
        }
    }

    private static void CollectLocalOnly(IWorldElement element, List<string> path, List<PreservedLocal> output)
    {
        if (LocalOnlyComponent.IsExcludedFromSync(element))
        {
            output.Add(new PreservedLocal(element, path.ToArray()));
            return;
        }

        path.Add(element.Name ?? "");
        foreach (var child in element.Children)
            CollectLocalOnly(child, path, output);
        path.RemoveAt(path.Count - 1);
    }

    private static IWorldElement? ResolveLocalOnlyParent(World world, string[] parentPath)
    {
        IWorldElement? current = null;
        foreach (var segment in parentPath)
        {
            var siblings = current?.Children ?? world.Root;
            current = siblings.FirstOrDefault(e =>
                string.Equals(e.Name, segment, StringComparison.OrdinalIgnoreCase));
            if (current == null) return null;
        }
        return current;
    }

    private static Dictionary<long, List<LiveMember>> CollectLiveMembers(World? world)
    {
        var map = new Dictionary<long, List<LiveMember>>();
        if (world?.Root == null) return map;
        foreach (var rootEl in world.Root.ToArray())
            CollectLiveMembersRecursive(rootEl, map);
        return map;
    }

    private static void CollectLiveMembersRecursive(IWorldElement el, Dictionary<long, List<LiveMember>> map)
    {
        if (el?.Components != null)
        {
            foreach (var comp in el.Components)
            {
                if (comp == null) continue;
                var t = comp.GetType();
                foreach (var prop in t.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
                {
                    if (!prop.CanRead || !prop.CanWrite) continue;
                    bool liveOnly = typeof(System.MulticastDelegate).IsAssignableFrom(prop.PropertyType)
                        || typeof(ISyncValue).IsAssignableFrom(prop.PropertyType)
                        || prop.GetCustomAttribute<MongoDB.Bson.Serialization.Attributes.BsonIgnoreAttribute>() != null;
                    if (!liveOnly) continue;
                    object? value;
                    try { value = prop.GetValue(comp); } catch { continue; }
                    if (value == null) continue;
                    if (!map.TryGetValue(el.Id, out var list)) map[el.Id] = list = new List<LiveMember>();
                    list.Add(new LiveMember { CompType = t.FullName ?? t.Name, PropName = prop.Name, Value = value });
                }
            }
        }
        if (el.Children != null)
            foreach (var child in el.Children.ToArray())
                CollectLiveMembersRecursive(child, map);
    }

    /// <summary>
    /// Fill gaps left by deserialization: for each replaced element, copy saved
    /// live-only values onto same-type components whose current value is unset.
    /// Real transferred data is never overwritten — only null/default holes fill.
    /// </summary>
    private static void RestoreLiveMembers(World? world, Dictionary<long, List<LiveMember>> saved)
    {
        if (world?.Root == null || saved.Count == 0) return;
        int restored = 0;
        foreach (var rootEl in world.Root.ToArray())
            restored += RestoreLiveMembersRecursive(rootEl, saved);
        if (restored > 0)
            Log.Information($"[Network] Restored {restored} live member(s) across world sync.");
    }

    private static int RestoreLiveMembersRecursive(IWorldElement el, Dictionary<long, List<LiveMember>> saved)
    {
        int restored = 0;
        if (el?.Components != null && saved.TryGetValue(el.Id, out var members))
        {
            foreach (var m in members)
            {
                IComponent? target = null;
                foreach (var c in el.Components)
                {
                    if (c != null && (c.GetType().FullName ?? c.GetType().Name) == m.CompType)
                    {
                        target = c;
                        break;
                    }
                }
                if (target == null) continue;
                var prop = target.GetType().GetProperty(m.PropName,
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance);
                if (prop == null || !prop.CanRead || !prop.CanWrite) continue;
                try
                {
                    if (!IsUnset(prop.GetValue(target), prop.PropertyType)) continue;
                    prop.SetValue(target, m.Value);
                    restored++;
                }
                catch { }
            }
        }
        if (el.Children != null)
            foreach (var child in el.Children.ToArray())
                restored += RestoreLiveMembersRecursive(child, saved);
        return restored;
    }

    private static bool IsUnset(object? value, Type type)
    {
        if (value == null) return true;
        if (type.IsValueType) return value.Equals(Activator.CreateInstance(type));
        if (value is string s) return s.Length == 0;
        return false;
    }

    // ── WorldArchive ────────────────────────────────────────────────

    public void HandleWorldArchive(MessageDTO message, bool debugMode)
    {
        try
        {
            var data = message.Message;
            int nameLen = BitConverter.ToInt32(data, 0);
            var fileName = Encoding.UTF8.GetString(data, 4, nameLen);
            var archiveBytes = data.AsSpan(4 + nameLen).ToArray();

            var worldName = Path.GetFileNameWithoutExtension(fileName);
            var tempDir = Path.Combine(Path.GetTempPath(), "V12Worlds", worldName + "_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);

            var tempPath = Path.Combine(Path.GetTempPath(), fileName);
            File.WriteAllBytes(tempPath, archiveBytes);
            ZipFile.ExtractToDirectory(tempPath, tempDir);
            File.Delete(tempPath);

            // Check if an AssetResolver already exists — if so, add a mount to it
            // instead of creating a new one (Registry.Register fails silently if name exists)
            var existingResolver = _root.Registry.Get<IAssetResolver>();
            if (existingResolver is V12AssetResolver vr)
            {
                vr.Mount(worldName, tempDir);
                Log.Information($"[Network] Added mount '{worldName}' → '{tempDir}' to existing AssetResolver");
            }
            else
            {
                var resolver = new V12AssetResolver();
                resolver.Mount(worldName, tempDir);
                _root.Registry.Register("AssetResolver", resolver);
                Log.Information($"[Network] Registered new AssetResolver with mount '{worldName}' → '{tempDir}'");
            }

            var templates = new WorldTemplateProvider();
            var templatesDir = Path.Combine(tempDir, "templates");
            if (Directory.Exists(templatesDir))
                templates.LoadFromDirectory(templatesDir);

            var existingTemplates = _root.Registry.Get<WorldTemplateProvider>();
            if (existingTemplates != null)
            {
                // Merge templates from the new archive
                if (Directory.Exists(templatesDir))
                    existingTemplates.LoadFromDirectory(templatesDir);
                Log.Information($"[Network] Merged templates into existing TemplateProvider");
            }
            else
            {
                _root.Registry.Register("TemplateProvider", templates);
                Log.Information($"[Network] Registered new TemplateProvider");
            }

            Log.Information($"[Network] V12World archive received: '{fileName}' ({archiveBytes.Length} bytes) → {tempDir}");

            // ── Also load the world from the extracted archive ──
            try
            {
                var worldXmlPath = Path.Combine(tempDir, "world.xml");
                if (!File.Exists(worldXmlPath))
                    worldXmlPath = Path.Combine(tempDir, "main.xml");
                if (File.Exists(worldXmlPath))
                {
                    var loadTemplates = existingTemplates ?? new WorldTemplateProvider();
                    var parser = new WorldMLParser { TemplateProvider = loadTemplates };
                    var parsedRoot = parser.ParseFile(worldXmlPath);
                    _loadedArchiveWorld = new World(parsedRoot.Name ?? worldName) { ExtractPath = tempDir, MountPoint = worldName };
                    _loadedArchiveWorld.AddElement(parsedRoot);
                    Log.Information($"[Network] Loaded world from archive XML: '{_loadedArchiveWorld.WorldName}' ({_loadedArchiveWorld.Root.Count} root elements, {CountElementsRecursive(_loadedArchiveWorld.Root)} total elements)");
                }
                else
                {
                    Log.Error($"[Network] No world.xml or main.xml found in extracted archive at {tempDir}");
                    _loadedArchiveWorld = null;
                }
            }
            catch (Exception loadEx)
            {
                Log.Error($"[Network] Failed to load world from archive: {loadEx.Message}");
                _loadedArchiveWorld = null;
            }
        }
        catch (Exception ex)
        {
            Log.Error($"[Network] Error processing WorldArchive: {ex.Message}");
        }
    }

    // ── WorldDelta ──────────────────────────────────────────────────

    /// <summary>
    /// Apply a host-authoritative element lifecycle batch: spawn the created elements
    /// (adopting the host's sequential ids so the same element has the same id on every
    /// peer) and despawn the deleted ones. Runs with DeltaTracker capture suppressed so
    /// applying a delta never re-broadcasts it back.
    /// </summary>
    public void HandleWorldDelta(MessageDTO message)
    {
        using var _zone = V12Profiler.BeginZone("Basic.WorldSync.HandleWorldDelta", V12Profiler.Colors.Runtime);

        WorldDeltaDTO delta = null;
        try { delta = AncientCompressor.Decompress<WorldDeltaDTO>(message.Message); }
        catch (Exception ex) { Log.Error($"[Network] Failed to deserialize WorldDelta: {ex.Message}"); }

        if (delta == null) return;
        var dt = _root.Registry.Get<DirtyTracker>("DirtyTracker");

        lock (_root)
        {
            foreach (var create in delta.Creates)
            {
                try { ApplyElementCreate(create, dt); }
                catch (Exception ex) { Log.Error($"[Network] Error applying element create '{create?.Element?.Name}': {ex.Message}"); }
            }

            foreach (var deleteId in delta.Deletes)
            {
                try { ApplyElementDelete(deleteId, dt); }
                catch (Exception ex) { Log.Error($"[Network] Error applying element delete {deleteId}: {ex.Message}"); }
            }
        }
    }

    private void ApplyElementCreate(ElementCreateDTO create, DirtyTracker? dt)
    {
        if (create?.Element == null) return;

        // Id already exists (duplicate delta / already applied) → skip.
        if (FindElement(create.WorldId, create.Element.Id) != null) return;

        var element = AncientCompressor.DecompressElement(create.Element);
        if (element == null) return;

        IWorldElement? parent = null;
        if (create.ParentId != 0)
            parent = FindElement(create.WorldId, create.ParentId);

            dt?.WithCaptureSuppressed(() =>
            {
                if (parent != null)
                {
                    parent.AddChild(element);
                    Log.Information($"[Network] WorldDelta create: '{element.Name}' (Id={element.Id}) attached to '{parent.Name}'");
                }
                else
                {
                    var world = ResolveDeltaWorld(create.WorldName, create.WorldId);
                    world?.AddElement(element);
                    Log.Information($"[Network] WorldDelta create: '{element.Name}' (Id={element.Id}) added to '{world?.WorldName}'");
                }

                // Host-owned subtree: never simulate locally, follow the host instead.
                MarkReplicatedRecursive(element);

                dt?.TrackElement(element);
            });
    }

    private void ApplyElementDelete(long deleteId, DirtyTracker? dt)
    {
        var element = _root.FindElement(e => e.Id == deleteId);
        if (element == null) return;

        dt?.WithCaptureSuppressed(() =>
        {
            dt?.UntrackElement(element);

            var world = _root.GetWorldForElement(element);
            if (world == null) return;

            var parent = element.Parent;
            world.DestroyElement(element);
            if (parent != null)
                Log.Information($"[Network] WorldDelta delete: '{element.Name}' (Id={element.Id}) removed from '{parent.Name}'");
            else
                Log.Information($"[Network] WorldDelta delete: '{element.Name}' (Id={element.Id}) removed from world");
        });
    }

    /// <summary>
    /// Resolve the local world a delta root-create belongs to. Prefers the world the
    /// client is actually viewing when it corresponds to the sender's world (clients
    /// receive the server world renamed "Server_&lt;name&gt;"), then a name match, then
    /// falls back to the selected world.
    /// </summary>
    private World? ResolveDeltaWorld(string? worldName, Guid worldId = default)
    {
        if (worldId != Guid.Empty)
        {
            if (_root.PersistentWorld.Id == worldId) return _root.PersistentWorld;
            foreach (var w in _root.Worlds)
                if (w.Id == worldId) return w;
        }

        if (_root.SelectedWorld != null)
        {
            var sw = _root.SelectedWorld.WorldName;
            if (sw == worldName || sw == "Server_" + worldName)
                return _root.SelectedWorld;
        }

        if (!string.IsNullOrEmpty(worldName))
        {
            foreach (var w in _root.Worlds)
            {
                if (w.WorldName == worldName || w.WorldName == "Server_" + worldName)
                    return w;
            }
        }

        return _root.SelectedWorld;
    }

    /// <summary>Find an element by id inside the world identified on the wire
    /// first, then fall back to the legacy global scan for old peers.</summary>
    private IWorldElement? FindElement(Guid worldId, long elementId)
    {
        if (worldId != Guid.Empty)
        {
            var world = ResolveDeltaWorld(null, worldId);
            var scoped = world?.FindElementById(elementId);
            if (scoped != null) return scoped;
        }
        return _root.FindElement(e => e.Id == elementId);
    }

    // ── WorldUpdate ─────────────────────────────────────────────────

    public void HandleWorldUpdate(MessageDTO message)
    {
        ComponentBatchDTO batch = null;
        try { batch = AncientCompressor.Decompress<ComponentBatchDTO>(message.Message); }
        catch { }

        if (batch == null || batch.Components.Count == 0) return;

        var dt = _root.Registry.Get<DirtyTracker>("DirtyTracker");

        lock (_root)
        {
            foreach (var snapshot in batch.Components)
            {
                if (snapshot.Payload == null || snapshot.Payload.Length == 0) continue;
                try
                {
                    var csDto = AncientCompressor.Decompress<ComponentSyncDTO>(snapshot.Payload);
                    var incoming = AncientCompressor.DecompressComponent(csDto);
                    if (incoming == null) continue;

                    if (ApplyComponentUpdateRecursive(incoming, snapshot.Id, snapshot.WorldId))
                        continue;

                    // Component not present locally: it was added to an existing element
                    // after creation (adds on brand-new elements arrive via the create delta).
                    // Attach it so later updates can match by id.
                    if (snapshot.ElementId != 0 && incoming.Id != 0)
                    {
                        var target = FindElement(snapshot.WorldId, snapshot.ElementId);
                        if (target != null && target.Components.Find(c => c.Id == incoming.Id) == null)
                        {
                            dt?.WithCaptureSuppressed(() => target.AddComponent(incoming));
                        }
                    }
                }
                catch { }
            }
        }
    }

    // ── WorldElementUpdate ────────────────────────────────────────────

    /// <summary>
    /// Apply a host-authoritative element state update: transform, name, description and
    /// parent. Elements not yet present locally are dropped — full-state updates repeat at
    /// ~30Hz so a missed update is self-corrected by the next one.
    /// </summary>
    public void HandleWorldElementUpdate(MessageDTO message)
    {
        ElementUpdateBatchDTO batch = null;
        try { batch = AncientCompressor.Decompress<ElementUpdateBatchDTO>(message.Message); }
        catch { }

        if (batch == null || batch.Elements.Count == 0) return;

        var dt = _root.Registry.Get<DirtyTracker>("DirtyTracker");

        lock (_root)
        {
            foreach (var update in batch.Elements)
            {
                try { ApplyElementUpdate(update, dt); }
                catch (Exception ex) { Log.Error($"[Network] Error applying element update {update?.Id}: {ex.Message}"); }
            }
        }
    }

    private void ApplyElementUpdate(ElementUpdateDTO update, DirtyTracker? dt)
    {
        if (update == null) return;
        var element = FindElement(update.WorldId, update.Id);
        if (element == null) return; // race: not created yet → drop, self-corrects

        dt?.WithCaptureSuppressed(() =>
        {
            element.Name = update.Name;
            element.Description = update.Description;
            if (update.Uid != Guid.Empty)
                element.Uid = update.Uid;

            var lt = element.LocalTransform;
            lt.Position = update.Position;
            lt.Rotation = update.Rotation;
            lt.Scale = update.Scale;
            element.LocalTransform = lt;

            var currentParentId = element.Parent?.Id ?? 0;
            if (currentParentId != update.ParentId)
                ReparentElement(element, update.ParentId);
        });
    }

    private void ReparentElement(IWorldElement element, long newParentId)
    {
        if (newParentId == 0)
        {
            var world = _root.GetWorldForElement(element);
            if (world == null) return;
            if (element.Parent != null)
                element.Parent.RemoveChild(element);
            if (!world.Root.Contains(element))
                world.AddElement(element);
        }
        else
        {
            var world = _root.GetWorldForElement(element);
            var newParent = world?.FindElementById(newParentId)
                ?? _root.FindElement(e => e.Id == newParentId);
            if (newParent == null) return;
            if (element.Parent != null)
                element.Parent.RemoveChild(element);
            newParent.AddChild(element);
        }
    }

    // ── ComponentRemoved ──────────────────────────────────────────────

    /// <summary>
    /// Apply a host-authoritative component removal batch: drop the listed components
    /// from the given element, with capture suppressed so the removal is never re-broadcast.
    /// </summary>
    public void HandleComponentRemoved(MessageDTO message)
    {
        ComponentRemovalDTO dto = null;
        try { dto = AncientCompressor.Decompress<ComponentRemovalDTO>(message.Message); }
        catch { }
        if (dto == null || dto.ComponentIds.Count == 0) return;

        var dt = _root.Registry.Get<DirtyTracker>("DirtyTracker");

        lock (_root)
        {
            var element = FindElement(dto.WorldId, dto.ElementId);
            if (element == null) return;

            foreach (var componentId in dto.ComponentIds)
            {
                try
                {
                    var comp = element.Components.Find(c => c.Id == componentId);
                    if (comp == null) continue;
                    dt?.WithCaptureSuppressed(() => element.RemoveComponent(comp));
                }
                catch { }
            }
        }
    }

    // ── Helper methods ──────────────────────────────────────────────

    private bool ApplyComponentUpdateRecursive(IComponent incoming, long targetId, Guid worldId = default)
    {
        if (worldId != Guid.Empty)
        {
            var world = ResolveDeltaWorld(null, worldId);
            if (world != null)
            {
                foreach (var element in world.Root)
                    if (TryApplyToElement(element, incoming, targetId))
                        return true;
            }
        }

        foreach (var w in _root.ActiveWorlds)
        {
            foreach (var element in w.Root)
            {
                if (TryApplyToElement(element, incoming, targetId))
                    return true;
            }
        }
        return false;
    }

    private static bool TryApplyToElement(IWorldElement element, IComponent incoming, long targetId)
    {
        var target = element.Components.Find(c => c.Id == targetId);
        if (target != null)
        {
            foreach (var prop in incoming.GetType()
                .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (prop.Name == "Id" || !prop.CanRead || !prop.CanWrite) continue;
                if (!ShouldCopyMember(prop)) continue;
                try { prop.SetValue(target, prop.GetValue(incoming)); } catch { }
            }
            return true;
        }

        foreach (var child in element.Children)
        {
            if (TryApplyToElement(child, incoming, targetId))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Members safe to copy from a deserialized DTO onto a live component.
    /// Code references and BSON-ignored members deserialize as default and
    /// must never overwrite live values — copying a null delegate is what
    /// nulled ButtonComponent.OnPressed across peers after the first press
    /// streamed it.
    /// </summary>
    private static readonly System.Collections.Generic.HashSet<string> _loggedSkippedMembers = new();

    private static bool ShouldCopyMember(System.Reflection.PropertyInfo prop)
    {
        bool skip = typeof(System.MulticastDelegate).IsAssignableFrom(prop.PropertyType)
            || typeof(ISyncValue).IsAssignableFrom(prop.PropertyType)
            || prop.GetCustomAttribute<MongoDB.Bson.Serialization.Attributes.BsonIgnoreAttribute>() != null;
        if (skip)
        {
            string key = prop.DeclaringType?.FullName + "." + prop.Name;
            lock (_loggedSkippedMembers)
            {
                if (_loggedSkippedMembers.Add(key))
                    Log.Information($"[Network] Skipping live-only member during update: {key}");
            }
        }
        return !skip;
    }

    /// <summary>
    /// Copy server-authoritative element and component IDs from the BSON-serialized
    /// server world into the locally-loaded archive world, so future WorldUpdate
    /// patches match by ID. Elements are matched by name (recursively).
    /// </summary>
    private static void SyncElementIds(World serverWorld, World localWorld)
    {
        foreach (var serverRoot in serverWorld.Root)
        {
            foreach (var localRoot in localWorld.Root)
            {
                SyncElementIdsRecursive(serverRoot, localRoot);
            }
        }
    }

    private static void SyncElementIdsRecursive(IWorldElement serverEl, IWorldElement localEl)
    {
        if (!string.Equals(serverEl.Name, localEl.Name, StringComparison.OrdinalIgnoreCase))
            return;

        localEl.Id = serverEl.Id;
        if (serverEl.Uid != Guid.Empty)
            localEl.Uid = serverEl.Uid;

        foreach (var serverComp in serverEl.Components)
        {
            foreach (var localComp in localEl.Components)
            {
                if (localComp.GetType() == serverComp.GetType()
                    && string.Equals(localComp.Name ?? "", serverComp.Name ?? "", StringComparison.OrdinalIgnoreCase))
                {
                    if (localComp is ComponentBase cb)
                        cb.Id = serverComp.Id;
                }
            }
        }

        foreach (var serverChild in serverEl.Children)
        {
            foreach (var localChild in localEl.Children)
            {
                SyncElementIdsRecursive(serverChild, localChild);
            }
        }
    }

    private static int CountElementsRecursive(List<IWorldElement> elements)
    {
        int count = 0;
        foreach (var el in elements)
        {
            count++;
            if (el.Children != null && el.Children.Count > 0)
                count += CountElementsRecursive(el.Children);
        }
        return count;
    }

    /// <summary>
    /// Flag a replicated element subtree (and every <see cref="PhysicsBodyComponent"/>
    /// beneath it) as host-owned so clients run those bodies as kinematic followers
    /// instead of locally simulating them.
    /// </summary>
    private static void MarkReplicatedRecursive(IWorldElement element)
    {
        if (element == null) return;
        var pbc = element.GetComponent<PhysicsBodyComponent>();
        // Host-authoritative following: synced bodies never simulate locally.
        // (Without this, every peer integrates its own copy and piles diverge —
        // identical engines wouldn't stay in sync either without lockstep.)
        if (pbc != null) pbc.IsReplicated = true;
        if (element.Children != null)
        {
            foreach (var child in element.Children)
                MarkReplicatedRecursive(child);
        }
    }
}
}
