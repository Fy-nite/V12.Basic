using System;
using System.Linq;
using System.Numerics;
using V12.Basic.Components;
using V12.Basic.Grabbing;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.UI;

namespace V12.Basic.Launcher;

/// <summary>
/// A physical socket: a shelf slot, a floppy drive bay, a tool holster. It
/// accepts a matching <see cref="SocketableComponent"/>, holds it in place, and
/// raises insert/remove events. Physics props stay at the world root and are
/// suspended through <see cref="ISocketPhysics"/> so they remain collidable and
/// grabbable. A <c>ComputerComponent</c> listens to the drive's socket and reads
/// the media data through a dynamic variable space.
/// </summary>
[ComponentEntry("GAMEPLAY", "Socket", SortOrder = 24, Icon = "plug-circle-check")]
public sealed class SocketComponent : ComponentBase
{
    public string SocketType { get; set; } = "Default";

    /// <summary>How close an item must be for auto-insert, in world units.</summary>
    public float SnapDistance { get; set; } = 0.25f;

    /// <summary>Parent the inserted item under the socket and zero its position.</summary>
    public bool Snap { get; set; } = true;

    /// <summary>Zero the inserted item's rotation as well as its position.</summary>
    public bool SnapRotation { get; set; } = true;

    /// <summary>Pull in a matching item that comes within <see cref="SnapDistance"/>.</summary>
    public bool AutoInsert { get; set; } = true;

    public bool Locked { get; set; }
    public bool EjectOnUse { get; set; }

    /// <summary>Optional comma-separated tags the item must carry.</summary>
    public string FilterTags { get; set; } = "";

    public IWorldElement? Occupant { get; private set; }
    public bool HasOccupant => Occupant != null;

    public event Action<SocketComponent, IWorldElement>? OnInsert;
    public event Action<SocketComponent, IWorldElement>? OnRemove;

    private IWorldElement? _originalParent;
    private TRS _originalTransform;
    private float _scanTimer;
    private float _cooldown;

    public override string Name => "Socket";
    public override string Description => "Holds a matching socketable item";

    public override void OnDetach(IWorldElement worldElement)
    {
        if (Occupant != null)
            TryEject();

        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        _cooldown = MathF.Max(0f, _cooldown - deltaTime);

        if (!AutoInsert || Locked || Occupant != null || _cooldown > 0f)
            return;

        _scanTimer -= deltaTime;
        if (_scanTimer > 0f)
            return;

        _scanTimer = 0.1f;

        var root = GameRoot.Instance;
        if (root == null || Owner == null)
            return;

        IWorldElement? best = null;
        float bestDistance = float.MaxValue;

        foreach (var item in root.FindElementsWithComponent<SocketableComponent>())
        {
            if (ReferenceEquals(item, Owner))
                continue;

            var socketable = item.GetComponent<SocketableComponent>();
            if (socketable == null || !socketable.CanSocket)
                continue;

            if (item.GetComponent<GrabbableComponent>() is { IsHeld: true })
                continue;

            if (!string.Equals(socketable.SocketType, SocketType, StringComparison.OrdinalIgnoreCase))
                continue;

            if (!TagsMatch(item, socketable))
                continue;

            float distance = Vector3.Distance(PositionOf(item), PositionOf(Owner));
            if (distance <= SnapDistance && distance < bestDistance)
            {
                bestDistance = distance;
                best = item;
            }
        }

        if (best != null)
        {
            var world = GameRoot.Instance?.FindOwningWorld(Owner);
            if (world != null && world.Lock.IsReadLockHeld)
                world.EnqueueAfterUpdate(() => TryInsert(best));
            else
                TryInsert(best);
        }
    }

    public bool TryInsert(IWorldElement item)
    {
        if (item == null || Owner == null || Occupant != null || Locked)
            return false;

        if (ReferenceEquals(item, Owner) || IsAncestor(item, Owner))
            return false;

        var socketable = item.GetComponent<SocketableComponent>();
        if (socketable == null || !socketable.CanSocket)
            return false;

        // An item already held by another socket is not up for grabs, even if
        // two pads scan it in the same tick.
        if (socketable.Socket != null && !ReferenceEquals(socketable.Socket, this))
            return false;

        if (item.GetComponent<GrabbableComponent>() is { IsHeld: true })
            return false;

        if (!string.Equals(socketable.SocketType, SocketType, StringComparison.OrdinalIgnoreCase))
            return false;

        if (!TagsMatch(item, socketable))
            return false;

        _originalParent = item.Parent;
        _originalTransform = item.LocalTransform;
        Occupant = item;
        _cooldown = 0.5f;
        socketable.SetSocket(this);

        var physics = item.Components.OfType<ISocketPhysics>().ToArray();

        if (physics.Length > 0)
        {
            // Physics props stay at the world root so their collider and body
            // remain valid. The socket only moves them and suspends simulation.
            var world = GameRoot.Instance?.FindOwningWorld(Owner);
            if (item.Parent != null)
                item.Parent.RemoveChild(item);
            if (world != null && !world.ContainsElement(item))
                world.AddElement(item);

            var pose = Owner.WorldTransform;
            if (Matrix4x4.Decompose(pose, out var _, out var rotation, out var position))
            {
                item.LocalTransform = new TRS(
                    position,
                    SnapRotation ? rotation : _originalTransform.Rotation,
                    _originalTransform.Scale);
            }

            foreach (var physicsComponent in physics)
                physicsComponent.OnSocketInserted(this);
        }
        else if (Snap)
        {
            Owner.AddChild(item);
            item.LocalTransform = new TRS(
                Vector3.Zero,
                SnapRotation ? Quaternion.Identity : _originalTransform.Rotation,
                _originalTransform.Scale);
        }

        try { OnInsert?.Invoke(this, item); } catch { }
        return true;
    }

    /// <summary>
    /// Remove the occupant. <paramref name="restoreTransform"/> puts the item
    /// back where it was before it snapped in; pass false when the caller is
    /// about to take control of it (grabbing it out of the socket) so it does
    /// not teleport away from the hand.
    /// </summary>
    public bool TryEject(bool restoreTransform = true)
    {
        var item = Occupant;
        if (item == null)
            return false;

        Occupant = null;
        var socketable = item.GetComponent<SocketableComponent>();
        socketable?.SetSocket(null);

        var physics = item.Components.OfType<ISocketPhysics>().ToArray();

        if (physics.Length > 0)
        {
            var pose = item.WorldTransform;

            if (_originalParent != null)
            {
                _originalParent.AddChild(item);
            }
            else if (item.Parent != null)
            {
                var world = GameRoot.Instance?.FindOwningWorld(Owner);
                item.Parent.RemoveChild(item);
                world?.AddElement(item);
            }

            item.LocalTransform = restoreTransform
                ? _originalTransform
                : WorldPoseToLocal(pose, item.Parent);

            foreach (var physicsComponent in physics)
                physicsComponent.OnSocketEjected(this);
        }
        else if (Snap && ReferenceEquals(item.Parent, Owner))
        {
            var pose = item.WorldTransform;

            if (_originalParent != null)
            {
                _originalParent.AddChild(item);
            }
            else
            {
                Owner.RemoveChild(item);
                GameRoot.Instance?.FindOwningWorld(Owner)?.AddElement(item);
            }

            item.LocalTransform = restoreTransform
                ? _originalTransform
                : WorldPoseToLocal(pose, item.Parent);
        }
        else if (restoreTransform)
        {
            item.LocalTransform = _originalTransform;
        }

        _originalParent = null;
        _cooldown = 0.5f;

        try { OnRemove?.Invoke(this, item); } catch { }
        return true;
    }

    private static TRS WorldPoseToLocal(Matrix4x4 pose, IWorldElement? parent)
    {
        if (parent == null)
        {
            Matrix4x4.Decompose(pose, out var worldScale, out var worldRotation, out var worldPosition);
            return new TRS(worldPosition, worldRotation, worldScale);
        }

        if (!Matrix4x4.Invert(parent.WorldTransform, out var inverse))
            inverse = Matrix4x4.Identity;

        var local = pose * inverse;

        Matrix4x4.Decompose(local, out var scale, out var rotation, out var position);
        return new TRS(position, rotation, scale);
    }

    private bool TagsMatch(IWorldElement item, SocketableComponent socketable)
    {
        string required = string.IsNullOrWhiteSpace(FilterTags)
            ? socketable.FilterTags
            : FilterTags;

        if (string.IsNullOrWhiteSpace(required))
            return true;

        var tags = item.GetComponent<TagComponent>();
        if (tags == null)
            return false;

        foreach (string tag in required.Split(',', StringSplitOptions.RemoveEmptyEntries))
            if (!tags.HasTag(tag.Trim()))
                return false;

        return true;
    }

    private static bool IsAncestor(IWorldElement possibleAncestor, IWorldElement element)
    {
        for (var current = element.Parent; current != null; current = current.Parent)
            if (ReferenceEquals(current, possibleAncestor))
                return true;

        return false;
    }

    private static Vector3 PositionOf(IWorldElement element)
    {
        var matrix = element.WorldTransform;
        return new Vector3(matrix.M41, matrix.M42, matrix.M43);
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Socket");
        inspector.String("Socket Type", () => SocketType, v => SocketType = v);
        inspector.Float("Snap Distance", () => SnapDistance, v => SnapDistance = v);
        inspector.Bool("Snap", () => Snap, v => Snap = v);
        inspector.Bool("Snap Rotation", () => SnapRotation, v => SnapRotation = v);
        inspector.Bool("Auto Insert", () => AutoInsert, v => AutoInsert = v);
        inspector.Bool("Locked", () => Locked, v => Locked = v);
        inspector.Bool("Eject On Use", () => EjectOnUse, v => EjectOnUse = v);
        inspector.String("Filter Tags", () => FilterTags, v => FilterTags = v);
        inspector.ReadOnly("Occupant", Occupant?.Name ?? "(empty)");
        inspector.Button("Eject", () => TryEject());
    }
}
