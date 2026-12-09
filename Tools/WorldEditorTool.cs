using System;
using System.Numerics;
using V12.Basic.Commands;
using V12.Basic.Grabbing;
using V12.Basic.Components;
using V12.Basic.Launcher;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;

namespace V12.Basic.Tools;

public enum WorldEditMode
{
    Select,
    Move,
    Rotate,
    Scale,
    Spawn,
    Inspect,
    Delete,
    Paint,
}

/// <summary>
/// The first working world editor tool. Select and inspect pick the element
/// under the laser; move previews a drag and commits one transform command on
/// release; rotate and scale push transform commands; spawn creates a static
/// box; delete removes the selection. Undo is bound to the tool's Use action.
/// A visible gizmo is a later layer.
/// </summary>
public sealed class WorldEditorTool : ITool
{
    public string Name => "world-editor";

    public WorldEditMode Mode { get; set; } = WorldEditMode.Select;

    /// <summary>Degrees per rotate step.</summary>
    public float RotateStep { get; set; } = 45f;

    /// <summary>Multiplier per scale step.</summary>
    public float ScaleStep { get; set; } = 1.1f;

    public bool SnapToGrid { get; set; }
    public float GridSize { get; set; } = 0.25f;

    public float SpawnColorR { get; set; } = 0.7f;
    public float SpawnColorG { get; set; } = 0.7f;
    public float SpawnColorB { get; set; } = 0.75f;

    public float PaintColorR { get; set; } = 0.2f;
    public float PaintColorG { get; set; } = 0.6f;
    public float PaintColorB { get; set; } = 0.9f;
    public float PaintColorA { get; set; } = 1f;
    public float PaintMetallic { get; set; } = 0.1f;
    public float PaintRoughness { get; set; } = 0.5f;

    private SelectionService? _selection;
    private CommandHistory? _history;
    private GizmoComponent? _gizmo;
    private EditorCommandNetwork? _network;
    private bool _ownsNetwork;

    /// <summary>
    /// Optional pre-built relay. When left null the tool attaches to the
    /// session's network link on its own.
    /// </summary>
    public EditorCommandNetwork? CommandNetwork { get; set; }

    private bool _dragging;
    private IWorldElement? _dragElement;
    private Vector3 _dragStartHit;
    private TRS _dragStart;
    private World? _dragWorld;

    public void Enter(in ToolContext context)
    {
        Resolve(context);
        SyncGizmo(context);
    }

    public void Exit(in ToolContext context)
    {
        CancelDrag();
        _gizmo?.SetTarget(null);
        _gizmo?.SetMode(GizmoMode.None);
        _gizmo = null;
        _selection = null;
        _history = null;

        if (_ownsNetwork)
            _network?.Dispose();

        _network = null;
        _ownsNetwork = false;
    }

    public void Tick(in ToolContext context, float deltaTime)
    {
        Resolve(context);
        SyncGizmo(context);

        if (Mode != WorldEditMode.Move && _dragging)
            CancelDrag();

        if (Mode != WorldEditMode.Move)
            return;

        // An element can change authority mid-drag (host reclaim, disconnect).
        if (_dragging && _dragElement != null && !CanEdit(context, _dragElement))
            CancelDrag();

        if (context.PrimaryHeld)
        {
            if (!_dragging && context.Hit.HasHit && _selection?.Selected is { } selected
                && CanEdit(context, selected))
            {
                _dragging = true;
                _dragElement = selected;
                _dragStartHit = context.Hit.Point;
                _dragStart = selected.LocalTransform;
                _dragWorld = context.Root.FindOwningWorld(selected);
            }

            if (_dragging && _dragElement != null && context.Hit.HasHit)
            {
                var worldDelta = context.Hit.Point - _dragStartHit;
                var localDelta = WorldDeltaToLocal(_dragElement, worldDelta);

                if (SnapToGrid)
                {
                    localDelta.X = Snap(localDelta.X);
                    localDelta.Z = Snap(localDelta.Z);
                }

                var transform = _dragStart;
                transform.Position += localDelta;
                _dragElement.LocalTransform = transform;
            }
        }
        else if (_dragging)
        {
            if (_dragElement != null && !CanEdit(context, _dragElement))
                CancelDrag();
            else
                CommitDrag();
        }
    }

    public void Primary(in ToolContext context)
    {
        Resolve(context);
        EnsureSelection(context);

        switch (Mode)
        {
            case WorldEditMode.Select:
            case WorldEditMode.Inspect:
                _selection?.Select(context.Hit.Element);
                break;
            case WorldEditMode.Rotate:
                Rotate(context, RotateStep);
                break;
            case WorldEditMode.Scale:
                Scale(context, ScaleStep);
                break;
            case WorldEditMode.Spawn:
                Spawn(context);
                break;
            case WorldEditMode.Delete:
                Delete(context);
                break;
            case WorldEditMode.Paint:
                Paint(context);
                break;
        }

        SyncGizmo(context);
    }

    public void Secondary(in ToolContext context)
    {
        Resolve(context);
        EnsureSelection(context);

        switch (Mode)
        {
            case WorldEditMode.Rotate:
                Rotate(context, -RotateStep);
                break;
            case WorldEditMode.Scale:
                Scale(context, 1f / MathF.Max(0.01f, ScaleStep));
                break;
            case WorldEditMode.Move:
                CancelDrag();
                _selection?.Clear();
                break;
            default:
                _selection?.Clear();
                break;
        }

        SyncGizmo(context);
    }

    public void Use(in ToolContext context)
    {
        Resolve(context);
        var world = context.Root.FindOwningWorld(context.Owner) ?? context.Root.SelectedWorld;

        if (_history?.TryUndo(world, out var command) == true)
            PublishHistory(context, command!, undo: true);

        SyncGizmo(context);
    }

    /// <summary>Redo the last undone edit and publish the new state.</summary>
    public void Redo(in ToolContext context)
    {
        Resolve(context);
        var world = context.Root.FindOwningWorld(context.Owner) ?? context.Root.SelectedWorld;

        if (_history?.TryRedo(world, out var command) == true)
            PublishHistory(context, command!, undo: false);

        SyncGizmo(context);
    }

    /// <summary>
    /// Publish the state produced by a local undo or redo. The command has
    /// already been applied locally; the relay only sends the result.
    /// </summary>
    private void PublishHistory(
        in ToolContext context,
        IWorldCommand command,
        bool undo)
    {
        if (_network == null)
            return;

        switch (command)
        {
            case TransformCommand transform:
            {
                var state = undo ? transform.Before : transform.After;
                _network.SendTransform(transform.Element, state, state);
                break;
            }

            case SpawnCommand spawn:
                if (undo)
                    _network.SendDelete(spawn.Element);
                else
                    _network.SendSpawn(spawn.Element, spawn.Parent, context.Owner);
                break;

            case DeleteCommand delete:
                if (undo)
                    _network.SendSpawn(
                        delete.Element,
                        delete.Parent,
                        context.Owner,
                        preserveIds: true);
                else
                    _network.SendDelete(delete.Element);
                break;

            case ReparentCommand reparent:
                _network.SendReparent(
                    reparent.Element,
                    undo ? reparent.OldParent : reparent.NewParent);
                break;

            case PropertyCommand property:
                _network.SendProperty(
                    property.Element,
                    property.Component,
                    property.PropertyName,
                    property.PropertyType,
                    undo ? property.OldValue : property.NewValue);
                break;

            case MaterialCommand material:
                _network.SendMaterial(
                    material.Element,
                    material.Material,
                    undo ? material.Before : material.After);
                break;

            case SocketCommand socket:
            {
                var owner = socket.Socket.Owner;
                if (owner == null)
                    break;

                if (socket.Insert)
                {
                    _network.SendSocket(
                        owner,
                        socket.Socket,
                        undo ? socket.PreviousOccupant : socket.Item,
                        insert: !undo);
                }
                else
                {
                    _network.SendSocket(
                        owner,
                        socket.Socket,
                        undo ? socket.PreviousOccupant : socket.Item,
                        insert: undo);
                }
                break;
            }

            case DuplicateCommand duplicate:
                if (undo)
                    _network.SendDelete(duplicate.Duplicate);
                else
                    _network.SendDuplicate(
                        duplicate.Duplicate,
                        duplicate.Parent,
                        context.Owner);
                break;
        }
    }

    private void Resolve(in ToolContext context)
    {
        _selection ??= context.Root.Registry.Get<SelectionService>();
        _history ??= context.Root.Registry.Get<CommandHistory>();

        _gizmo ??= context.Owner.GetComponent<GizmoComponent>()
            ?? context.Owner.FindChildByNameRecursive("Gizmo")?.GetComponent<GizmoComponent>()
            ?? context.Root.FindElement(el => el.GetComponent<GizmoComponent>() != null)
                ?.GetComponent<GizmoComponent>();

        if (_network == null && CommandNetwork != null)
        {
            _network = CommandNetwork;
            _ownsNetwork = false;
        }

        if (_network == null)
        {
            var world = context.Root.FindOwningWorld(context.Owner)
                ?? context.Root.SelectedWorld;
            if (world != null && context.Root.FindWorldSession(world) is { } session)
            {
                _network = EditorCommandNetwork.Attach(session);
                _ownsNetwork = _network != null;
            }
        }
    }

    private void SyncGizmo(in ToolContext context)
    {
        if (_gizmo == null)
            return;

        var selected = _selection?.Selected;
        bool editable = selected != null && CanEdit(context, selected);

        _gizmo.SetTarget(editable ? selected : null);
        _gizmo.SetMode(Mode switch
        {
            WorldEditMode.Move => GizmoMode.Move,
            WorldEditMode.Rotate => GizmoMode.Rotate,
            WorldEditMode.Scale => GizmoMode.Scale,
            _ => GizmoMode.None,
        });
    }

    /// <summary>
    /// True when the local user simulates the element and may edit it. A solo or
    /// hosted session allows everything; a remote element owned by another
    /// player is rejected.
    /// </summary>
    private static bool CanEdit(in ToolContext context, IWorldElement? element)
        => element != null && !SimulationAuthority.NeedsClaim(context.Root, element);

    private void EnsureSelection(in ToolContext context)
    {
        if (_selection?.Selected == null && context.Hit.Element != null)
            _selection?.Select(context.Hit.Element);
    }

    private void Rotate(in ToolContext context, float degrees)
    {
        if (_selection?.Selected is not { } selected || !CanEdit(context, selected))
            return;

        var world = context.Root.FindOwningWorld(selected);
        if (world == null)
            return;

        var before = selected.LocalTransform;
        var after = before;
        var yaw = degrees * (MathF.PI / 180f);
        after.Rotation = Quaternion.CreateFromYawPitchRoll(yaw, 0f, 0f) * before.Rotation;

        if (_history?.Execute(new TransformCommand(selected, before, after), world) == true)
            _network?.SendTransform(selected, before, after);
    }

    private void Scale(in ToolContext context, float factor)
    {
        if (_selection?.Selected is not { } selected || !CanEdit(context, selected))
            return;

        var world = context.Root.FindOwningWorld(selected);
        if (world == null)
            return;

        var before = selected.LocalTransform;
        var after = before;
        after.Scale = before.Scale * MathF.Max(0.01f, factor);

        if (_history?.Execute(new TransformCommand(selected, before, after), world) == true)
            _network?.SendTransform(selected, before, after);
    }

    private void Spawn(in ToolContext context)
    {
        if (!CanEdit(context, context.Owner))
            return;

        var world = context.Root.FindOwningWorld(context.Owner) ?? context.Root.SelectedWorld;
        if (world == null)
            return;

        var position = context.Hit.HasHit
            ? context.Hit.Point + context.Hit.Normal * 0.5f
            : context.Owner.LocalTransform.Position + new Vector3(0f, 1f, 0f);

        var element = new Element("Spawned")
        {
            Uid = Guid.NewGuid(),
            LocalTransform = new TRS(position, Quaternion.Identity, Vector3.One),
        };

        IComponent[] components =
        {
            new MeshComponent
            {
                Name = "Mesh",
                Shape = MeshShape.Box,
                Width = 1f,
                Height = 1f,
                Depth = 1f,
            },
            new MeshRendererComponent { MeshTargetName = "Mesh" },
            new MaterialComponent
            {
                R = SpawnColorR,
                G = SpawnColorG,
                B = SpawnColorB,
                Roughness = 0.7f,
            },
            new ColliderComponent
            {
                Shape = MeshShape.Box,
                Width = 1f,
                Height = 1f,
                Depth = 1f,
            },
            new PhysicsBodyComponent { BodyType = PhysicsBodyType.Static },
        };

        // A client does not add the element locally: the host assigns the ids
        // and broadcasts the authoritative copy, including back to the author.
        // Components are not attached on this throwaway payload element, so a
        // discarded spawn cannot register with local systems.
        bool clientOnly = _network != null && !_network.IsHost;
        foreach (var component in components)
        {
            if (clientOnly)
                element.Components.Add(component);
            else
                element.AddComponent(component);
        }

        if (clientOnly)
        {
            _network!.SendSpawn(element, actor: context.Owner);
            return;
        }

        _history?.Execute(new SpawnCommand(element), world);
        _selection?.Select(element);
        _network?.SendSpawn(element, actor: context.Owner);
    }

    private void Delete(in ToolContext context)
    {
        if (_selection?.Selected is not { } selected || !CanEdit(context, selected))
            return;

        var world = context.Root.FindOwningWorld(selected);
        if (world == null)
            return;

        if (_history?.Execute(new DeleteCommand(selected), world) == true)
            _network?.SendDelete(selected);

        _selection?.Clear();
    }

    /// <summary>
    /// Move the selected element under <paramref name="newParent"/>, or the
    /// world root when it is null. The world pose is preserved.
    /// </summary>
    public bool Reparent(in ToolContext context, IWorldElement? newParent)
    {
        Resolve(context);

        if (_selection?.Selected is not { } selected || !CanEdit(context, selected))
            return false;

        if (ReferenceEquals(selected, newParent))
            return false;

        if (newParent != null && IsDescendantOf(newParent, selected))
            return false;

        if (ReferenceEquals(selected.Parent, newParent))
            return false;

        var world = context.Root.FindOwningWorld(selected);
        if (world == null)
            return false;

        var command = new ReparentCommand(selected, newParent);
        if (_history?.Execute(command, world) != true)
            return false;

        _network?.SendReparent(selected, newParent);
        SyncGizmo(context);
        return true;
    }

    private static bool IsDescendantOf(IWorldElement candidate, IWorldElement ancestor)
    {
        for (var current = candidate; current != null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Paint the hit element's material with the tool's current paint colour and
    /// PBR settings. Reuses <see cref="MaterialCommand"/> for undo and network
    /// replication.
    /// </summary>
    private void Paint(in ToolContext context)
    {
        var target = context.Hit.Element ?? _selection?.Selected;
        if (target == null || !CanEdit(context, target))
            return;

        var material = FindMaterial(target);
        if (material == null)
            return;

        var owner = material.Owner ?? target;
        if (!CanEdit(context, owner))
            return;

        var world = context.Root.FindOwningWorld(owner);
        if (world == null)
            return;

        var after = MaterialState.Capture(material);
        after.R = PaintColorR;
        after.G = PaintColorG;
        after.B = PaintColorB;
        after.A = PaintColorA;
        after.Metallic = PaintMetallic;
        after.Roughness = PaintRoughness;

        var command = new MaterialCommand(owner, material, after);
        if (_history?.Execute(command, world) != true)
            return;

        _network?.SendMaterial(owner, material, command.After);
        _selection?.Select(owner);
    }

    private static MaterialComponent? FindMaterial(IWorldElement element)
    {
        var material = element.GetComponent<MaterialComponent>();
        if (material != null)
            return material;

        foreach (var child in element.Children)
        {
            var found = FindMaterial(child);
            if (found != null)
                return found;
        }

        return null;
    }

    /// <summary>
    /// Set a writable property on a component of the selected element. The
    /// value is converted to the property type by <see cref="PropertyCommand"/>.
    /// </summary>
    public bool SetProperty(
        in ToolContext context,
        IComponent component,
        string propertyName,
        object? value)
    {
        Resolve(context);

        if (_selection?.Selected is not { } selected || !CanEdit(context, selected))
            return false;

        if (component == null || !selected.Components.Contains(component))
            return false;

        var world = context.Root.FindOwningWorld(selected);
        if (world == null)
            return false;

        var command = PropertyCommand.TryCreate(selected, component, propertyName, value);
        if (command == null)
            return false;

        if (_history?.Execute(command, world) != true)
            return false;

        _network?.SendProperty(
            selected,
            component,
            command.PropertyName,
            command.PropertyType,
            command.NewValue);
        return true;
    }

    /// <summary>
    /// Replace the selected element's material with a snapshot. The command
    /// captures the previous surface for undo.
    /// </summary>
    public bool SetMaterial(
        in ToolContext context,
        MaterialComponent material,
        MaterialState after)
    {
        Resolve(context);

        if (_selection?.Selected is not { } selected || !CanEdit(context, selected))
            return false;

        if (material == null || after == null || !selected.Components.Contains(material))
            return false;

        var world = context.Root.FindOwningWorld(selected);
        if (world == null)
            return false;

        var command = new MaterialCommand(selected, material, after);
        if (_history?.Execute(command, world) != true)
            return false;

        _network?.SendMaterial(selected, material, command.After);
        return true;
    }

    /// <summary>
    /// Insert an item into a socket or eject its current occupant. The socket
    /// must be on the selected element; both the socket and the item must be
    /// locally simulated.
    /// </summary>
    public bool SetSocket(
        in ToolContext context,
        SocketComponent socket,
        IWorldElement? item,
        bool insert)
    {
        Resolve(context);

        if (_selection?.Selected is not { } selected || !CanEdit(context, selected))
            return false;

        if (socket == null || !selected.Components.Contains(socket))
            return false;

        var targetItem = insert ? item : socket.Occupant;
        if (insert && targetItem == null)
            return false;
        if (!insert && targetItem == null)
            return false;
        if (targetItem != null && !CanEdit(context, targetItem))
            return false;

        var world = context.Root.FindOwningWorld(selected);
        if (world == null)
            return false;

        var command = new SocketCommand(socket, item, insert);
        if (_history?.Execute(command, world) != true)
            return false;

        _network?.SendSocket(selected, socket, command.Item, command.Insert);
        return true;
    }

    /// <summary>
    /// Deep-copy the selected element under the same parent, or under
    /// <paramref name="parent"/> when supplied. The copy gets fresh ids/uids.
    /// </summary>
    public bool Duplicate(in ToolContext context, IWorldElement? parent = null)
    {
        Resolve(context);

        if (_selection?.Selected is not { } selected || !CanEdit(context, selected))
            return false;

        var targetParent = parent ?? selected.Parent;
        if (targetParent != null && !CanEdit(context, targetParent))
            return false;

        var world = context.Root.FindOwningWorld(selected);
        if (world == null)
            return false;

        var command = DuplicateCommand.TryCreate(selected, targetParent);
        if (command == null)
            return false;

        if (_history?.Execute(command, world) != true)
            return false;

        var session = context.Root.FindWorldSession(world);
        if (session is { Authority: WorldAuthority.Remote, LocalPlayerId: > 0 })
            session.Authorities.Assign(world, command.Duplicate, session.LocalPlayerId);

        _selection?.Select(command.Duplicate);
        _network?.SendDuplicate(command.Duplicate, command.Parent, context.Owner);
        SyncGizmo(context);
        return true;
    }

    private void CommitDrag()
    {
        _dragging = false;

        if (_dragElement != null && _dragWorld != null)
        {
            var after = _dragElement.LocalTransform;
            if (Vector3.DistanceSquared(after.Position, _dragStart.Position) > 1e-8f
                && _history?.Execute(
                    new TransformCommand(_dragElement, _dragStart, after), _dragWorld) == true)
                _network?.SendTransform(_dragElement, _dragStart, after);
        }

        _dragElement = null;
        _dragWorld = null;
    }

    private void CancelDrag()
    {
        if (_dragging && _dragElement != null)
            _dragElement.LocalTransform = _dragStart;

        _dragging = false;
        _dragElement = null;
        _dragWorld = null;
    }

    private float Snap(float value)
        => GridSize <= 0f ? value : MathF.Round(value / GridSize) * GridSize;

    private static Vector3 WorldDeltaToLocal(IWorldElement element, Vector3 worldDelta)
    {
        if (element.Parent == null)
            return worldDelta;

        var parent = element.Parent.WorldTransform;
        if (!Matrix4x4.Invert(parent, out var inverse))
            return worldDelta;

        var origin = Vector3.Transform(Vector3.Zero, inverse);
        var point = Vector3.Transform(worldDelta, inverse);
        return point - origin;
    }
}
