using System;
using System.Collections.Generic;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Core.UI;

namespace V12.Basic.Grabbing;

public enum GrabMode
{
    Auto,
    Parent,
    Spring,
}

/// <summary>
/// A volume grabber: everything inside the sphere that carries a
/// <see cref="GrabbableComponent"/> is held under one shared slot. Parented
/// items follow the slot transform; dynamic bodies stay at the world root and
/// are driven by a velocity spring, because the physics system assumes
/// simulated bodies are root-level.
/// </summary>
[ComponentEntry("GAMEPLAY", "Grab Sphere", SortOrder = 14, Icon = "hand")]
public sealed class GrabSphereComponent : ComponentBase
{
    public float Radius { get; set; } = 0.5f;
    public int MaxTargets { get; set; }
    public bool RequireGrabbable { get; set; } = true;
    public GrabMode Mode { get; set; } = GrabMode.Auto;

    public float FollowSharpness { get; set; } = 18f;
    public float MaxFollowSpeed { get; set; } = 12f;
    public float BreakDistance { get; set; } = 1.5f;
    public float ThrowMultiplier { get; set; } = 1f;
    public float MaxThrowSpeed { get; set; } = 12f;

    /// <summary>Local offset of the shared hold slot from the owner.</summary>
    public Vector3 HoldOffset { get; set; }

    public override string Name => "Grab Sphere";
    public override string Description => "Volume grabber with one shared hold slot";

    public int HeldCount => _held.Count;
    public IWorldElement? Slot => _slot;

    public event Action<GrabSphereComponent, IWorldElement>? Grabbed;
    public event Action<GrabSphereComponent, IWorldElement>? Released;

    private sealed class Held
    {
        public required IWorldElement Element;
        public required GrabbableComponent Grabbable;
        public required bool Parented;
        public IWorldElement? OriginalParent;
        public TRS OriginalTransform;
        public IPhysicsBody? Body;
        public float SavedGravity;
        public bool SavedLock;
        public Vector3 Offset;
        public Vector3 PreviousTarget;
        public bool HasPrevious;
        public Vector3 TargetVelocity;
    }

    private readonly List<Held> _held = new();
    private IWorldElement? _slot;
    private bool _slotCreatedByMe;
    private IWorldElement? _owner;
    private float _scanTimer;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;

        _slot = worldElement.FindChildByName("GrabSlot");
        _slotCreatedByMe = false;
        if (_slot == null)
        {
            _slot = new Element("GrabSlot");
            _slot.LocalTransform = new TRS(HoldOffset, Quaternion.Identity, Vector3.One);
            _slotCreatedByMe = true;
            worldElement.AddChild(_slot);
        }

        // WorldML attaches components before parsing nested elements, so an
        // authored GrabSlot lands after OnAttach. Adopt it on arrival instead
        // of stacking a second slot beside it.
        if (worldElement is Element ownerElement)
        {
            ownerElement.ChildAdded -= OnOwnerChildAdded;
            ownerElement.ChildAdded += OnOwnerChildAdded;
        }
    }

    private void OnOwnerChildAdded(IWorldElement child)
    {
        if (_owner == null || _slot == null || ReferenceEquals(child, _slot)) return;
        if (!string.Equals(child.Name, "GrabSlot", StringComparison.OrdinalIgnoreCase)) return;

        if (_slotCreatedByMe)
        {
            var mine = _slot;
            _slot = child;
            _slotCreatedByMe = false;
            _owner.RemoveChild(mine);
        }
        else
        {
            _owner.RemoveChild(child);
        }
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        ReleaseAll();

        if (worldElement is Element ownerElement)
            ownerElement.ChildAdded -= OnOwnerChildAdded;

        if (_slot != null)
        {
            _owner?.RemoveChild(_slot);
            _slot = null;
        }
        _slotCreatedByMe = false;

        _owner = null;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_owner == null || _slot == null)
            return;

        _scanTimer -= deltaTime;
        if (_scanTimer <= 0f)
        {
            _scanTimer = 0.1f;
            Scan();
        }

        UpdateHeld(MathF.Max(deltaTime, 1e-4f));
    }

    /// <summary>Grab one item explicitly, bypassing the sphere scan.</summary>
    public bool TryGrab(IWorldElement item)
    {
        if (item == null || _slot == null || ReferenceEquals(item, _owner))
            return false;

        var grabbable = item.GetComponent<GrabbableComponent>();
        if (grabbable == null || !grabbable.CanGrab || grabbable.IsHeld)
            return false;

        if (MaxTargets > 0 && _held.Count >= MaxTargets)
            return false;

        var bodyComponent = item.GetComponent<PhysicsBodyComponent>();
        var body = bodyComponent?.Body;
        bool dynamic = body?.IsDynamic == true
            || bodyComponent?.BodyType == PhysicsBodyType.Dynamic;

        var mode = Mode;
        if (mode == GrabMode.Auto)
            mode = dynamic ? GrabMode.Spring : GrabMode.Parent;

        // Never parent a simulated body. If the caller asked for Parent on a
        // dynamic body, fall back to the spring.
        if (mode == GrabMode.Parent && dynamic)
            mode = GrabMode.Spring;

        // A dynamic body with no backend body yet cannot be sprung; leave it.
        if (mode == GrabMode.Spring && body == null)
            return false;

        var held = new Held
        {
            Element = item,
            Grabbable = grabbable,
            Parented = mode == GrabMode.Parent,
        };

        if (held.Parented)
        {
            held.OriginalParent = item.Parent;
            held.OriginalTransform = item.LocalTransform;
            _slot.AddChild(item);
            item.LocalTransform = new TRS(Vector3.Zero, held.OriginalTransform.Rotation, held.OriginalTransform.Scale);
        }
        else
        {
            held.Body = body!;
            held.SavedGravity = body!.GravityScale;
            held.SavedLock = body.LockRotation;
            held.Offset = body.Position - SlotPosition();
            held.PreviousTarget = body.Position;
            held.HasPrevious = true;

            body.GravityScale = 0f;
            body.LockRotation = true;
            body.LinearVelocity = Vector3.Zero;
            body.AngularVelocity = Vector3.Zero;
        }

        grabbable.SetHeld(true);
        _held.Add(held);

        try { Grabbed?.Invoke(this, item); } catch { }
        return true;
    }

    public void ReleaseAll()
    {
        for (int i = _held.Count - 1; i >= 0; i--)
            Release(i);
    }

    private void Scan()
    {
        var root = GameRoot.Instance;
        if (root == null || _slot == null)
            return;

        if (MaxTargets > 0 && _held.Count >= MaxTargets)
            return;

        foreach (var item in root.FindElementsWithComponent<GrabbableComponent>())
        {
            if (MaxTargets > 0 && _held.Count >= MaxTargets)
                break;

            if (ReferenceEquals(item, _owner) || ReferenceEquals(item, _slot))
                continue;

            var grabbable = item.GetComponent<GrabbableComponent>();
            if (grabbable == null || !grabbable.CanGrab || grabbable.IsHeld)
                continue;

            if (RequireGrabbable && item.GetComponent<GrabbableComponent>() == null)
                continue;

            if (Vector3.Distance(PositionOf(item), SlotPosition()) <= Radius)
                TryGrab(item);
        }
    }

    private void UpdateHeld(float deltaTime)
    {
        for (int i = _held.Count - 1; i >= 0; i--)
        {
            var held = _held[i];
            if (held.Parented)
                continue;

            var body = held.Body;
            if (body == null)
            {
                Release(i);
                continue;
            }

            var target = SlotPosition() + held.Offset;
            if (held.HasPrevious)
                held.TargetVelocity = (target - held.PreviousTarget) / deltaTime;

            held.PreviousTarget = target;
            held.HasPrevious = true;

            var error = target - body.Position;
            if (error.LengthSquared() > BreakDistance * BreakDistance)
            {
                Release(i);
                continue;
            }

            var velocity = error * FollowSharpness;
            if (velocity.LengthSquared() > MaxFollowSpeed * MaxFollowSpeed)
                velocity = Vector3.Normalize(velocity) * MaxFollowSpeed;

            body.LinearVelocity = velocity;
        }
    }

    private void Release(int index)
    {
        var held = _held[index];
        _held.RemoveAt(index);

        if (held.Parented)
        {
            if (held.OriginalParent != null)
            {
                held.OriginalParent.AddChild(held.Element);
            }
            else
            {
                _slot?.RemoveChild(held.Element);
                GameRoot.Instance?.FindOwningWorld(_owner)?.AddElement(held.Element);
            }

            held.Element.LocalTransform = held.OriginalTransform;
        }
        else if (held.Body != null)
        {
            held.Body.GravityScale = held.SavedGravity;
            held.Body.LockRotation = held.SavedLock;

            var velocity = held.TargetVelocity * ThrowMultiplier;
            if (velocity.LengthSquared() > MaxThrowSpeed * MaxThrowSpeed)
                velocity = Vector3.Normalize(velocity) * MaxThrowSpeed;
            held.Body.LinearVelocity = velocity;
        }

        held.Grabbable.SetHeld(false);
        try { Released?.Invoke(this, held.Element); } catch { }
    }

    private Vector3 SlotPosition() => _slot == null ? Vector3.Zero : PositionOf(_slot);

    private static Vector3 PositionOf(IWorldElement element)
    {
        var matrix = element.WorldTransform;
        return new Vector3(matrix.M41, matrix.M42, matrix.M43);
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Grab Sphere");
        inspector.Float("Radius", () => Radius, v => Radius = v);
        inspector.Int("Max Targets", () => MaxTargets, v => MaxTargets = v);
        inspector.Bool("Require Grabbable", () => RequireGrabbable, v => RequireGrabbable = v);
        inspector.Enum("Mode", () => Mode, v => Mode = v);
        inspector.Float("Follow Sharpness", () => FollowSharpness, v => FollowSharpness = v);
        inspector.Float("Max Follow Speed", () => MaxFollowSpeed, v => MaxFollowSpeed = v);
        inspector.Float("Break Distance", () => BreakDistance, v => BreakDistance = v);
        inspector.Float("Throw Multiplier", () => ThrowMultiplier, v => ThrowMultiplier = v);
        inspector.Float("Max Throw Speed", () => MaxThrowSpeed, v => MaxThrowSpeed = v);
        inspector.ReadOnly("Held", HeldCount);
        inspector.Button("Release All", ReleaseAll);
    }
}
