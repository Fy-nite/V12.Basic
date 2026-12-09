using System;
using System.Numerics;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.UI;

namespace V12.Basic.Tools;

public enum GizmoMode
{
    None,
    Move,
    Rotate,
    Scale,
}

/// <summary>
/// World-space move/rotate/scale handles for the world editor. The component
/// creates three transient handle groups, shows only the active mode, and
/// follows the selected element. The editor calls <see cref="SetMode"/> and
/// <see cref="SetTarget"/>; the handles never write the selection.
/// </summary>
[ComponentEntry("GAMEPLAY", "Gizmo", SortOrder = 28, Icon = "arrows")]
public sealed class GizmoComponent : ComponentBase
{
    public GizmoMode Mode { get; private set; } = GizmoMode.None;
    public IWorldElement? Target { get; private set; }
    public bool Visible { get; private set; } = true;

    public IWorldElement? Root => _root;
    public IWorldElement? MoveHandles => _moveRoot;
    public IWorldElement? RotateHandles => _rotateRoot;
    public IWorldElement? ScaleHandles => _scaleRoot;

    public override string Name => "Gizmo";
    public override string Description => "Move/rotate/scale handles for the world editor";

    private IWorldElement? _root;
    private IWorldElement? _moveRoot;
    private IWorldElement? _rotateRoot;
    private IWorldElement? _scaleRoot;

    private static readonly Vector3 XColor = new(0.9f, 0.16f, 0.16f);
    private static readonly Vector3 YColor = new(0.18f, 0.82f, 0.22f);
    private static readonly Vector3 ZColor = new(0.2f, 0.45f, 0.95f);

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);

        _root = new Element("Gizmo");
        _root.AddComponent(new NonPersistentComponent());
        worldElement.GetRoot().AddChild(_root);

        _moveRoot = CreateGroup("GizmoMove");
        _rotateRoot = CreateGroup("GizmoRotate");
        _scaleRoot = CreateGroup("GizmoScale");

        BuildAxisHandles(_moveRoot, 0.9f, 0.025f, 0.12f);
        BuildRings(_rotateRoot, 0.9f, 12);
        BuildAxisHandles(_scaleRoot, 0.9f, 0.032f, 0.16f);

        ApplyVisibility();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_root != null)
            _root.Parent?.RemoveChild(_root);

        _root = null;
        _moveRoot = null;
        _rotateRoot = null;
        _scaleRoot = null;
        Target = null;
        Mode = GizmoMode.None;

        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        ApplyVisibility();

        if (_root == null || _root.Parent == null || Target == null || !Visible || Mode == GizmoMode.None)
            return;

        var matrix = Target.WorldTransform;
        var worldPosition = new Vector3(matrix.M41, matrix.M42, matrix.M43);
        var parent = _root.Parent.WorldTransform;

        if (Matrix4x4.Invert(parent, out var inverse))
            worldPosition = Vector3.Transform(worldPosition, inverse);

        // Keep the handles world-aligned even when the owner is a rotated rig.
        var parentRotation = Matrix4x4.Decompose(parent, out _, out var rotation, out _)
            ? rotation
            : Quaternion.Identity;

        _root.LocalTransform = new TRS(
            worldPosition,
            Quaternion.Conjugate(parentRotation),
            Vector3.One);
    }

    public void SetMode(GizmoMode mode)
    {
        Mode = mode;
        ApplyVisibility();
    }

    public void SetTarget(IWorldElement? target)
    {
        Target = target;
        ApplyVisibility();
    }

    public void Show(bool visible)
    {
        Visible = visible;
        ApplyVisibility();
    }

    private IWorldElement CreateGroup(string name)
    {
        var group = new Element(name);
        _root!.AddChild(group);
        return group;
    }

    private void BuildAxisHandles(IWorldElement group, float length, float thickness, float tipSize)
    {
        AddBox(group, "XBar", new Vector3(length * 0.5f, 0f, 0f),
            new Vector3(length, thickness, thickness), XColor);
        AddBox(group, "YBar", new Vector3(0f, length * 0.5f, 0f),
            new Vector3(thickness, length, thickness), YColor);
        AddBox(group, "ZBar", new Vector3(0f, 0f, length * 0.5f),
            new Vector3(thickness, thickness, length), ZColor);

        AddBox(group, "XTip", new Vector3(length, 0f, 0f),
            new Vector3(tipSize, tipSize, tipSize), XColor);
        AddBox(group, "YTip", new Vector3(0f, length, 0f),
            new Vector3(tipSize, tipSize, tipSize), YColor);
        AddBox(group, "ZTip", new Vector3(0f, 0f, length),
            new Vector3(tipSize, tipSize, tipSize), ZColor);
    }

    private void BuildRings(IWorldElement group, float radius, int segments)
    {
        AddRing(group, Vector3.UnitX, radius, segments, XColor);
        AddRing(group, Vector3.UnitY, radius, segments, YColor);
        AddRing(group, Vector3.UnitZ, radius, segments, ZColor);
    }

    private static void AddRing(
        IWorldElement group,
        Vector3 axis,
        float radius,
        int segments,
        Vector3 color)
    {
        for (int i = 0; i < segments; i++)
        {
            float angle = MathF.PI * 2f * i / segments;
            float c = MathF.Cos(angle);
            float s = MathF.Sin(angle);

            Vector3 position = axis == Vector3.UnitX
                ? new Vector3(0f, c * radius, s * radius)
                : axis == Vector3.UnitY
                    ? new Vector3(c * radius, 0f, s * radius)
                    : new Vector3(c * radius, s * radius, 0f);

            AddBox(group, $"Ring{i}", position, new Vector3(0.06f, 0.06f, 0.06f), color);
        }
    }

    private static void AddBox(
        IWorldElement parent,
        string name,
        Vector3 position,
        Vector3 size,
        Vector3 color)
    {
        var handle = new Element(name);
        handle.LocalTransform = new TRS(position, Quaternion.Identity, Vector3.One);
        handle.AddComponent(new MeshComponent
        {
            Name = "Mesh",
            Shape = MeshShape.Box,
            Width = size.X,
            Height = size.Y,
            Depth = size.Z,
        });
        handle.AddComponent(new MeshRendererComponent { MeshTargetName = "Mesh" });
        handle.AddComponent(new MaterialComponent
        {
            R = color.X,
            G = color.Y,
            B = color.Z,
            A = 1f,
            Unlit = true,
            EmissionR = color.X,
            EmissionG = color.Y,
            EmissionB = color.Z,
            EmissionEnergy = 0.4f,
        });
        parent.AddChild(handle);
    }

    private void ApplyVisibility()
    {
        bool show = Visible && Target != null && Mode != GizmoMode.None;

        if (_root != null) _root.Active = show;
        if (_moveRoot != null) _moveRoot.Active = show && Mode == GizmoMode.Move;
        if (_rotateRoot != null) _rotateRoot.Active = show && Mode == GizmoMode.Rotate;
        if (_scaleRoot != null) _scaleRoot.Active = show && Mode == GizmoMode.Scale;
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Gizmo");
        inspector.Enum("Mode", () => Mode, SetMode);
        inspector.Bool("Visible", () => Visible, Show);
        inspector.ReadOnly("Target", Target?.Name ?? "(none)");
    }
}
