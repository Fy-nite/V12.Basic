using System;
using System.Numerics;
using V12.Basic.Components;
using V12.Components;
using V12.Components.Renderables;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;
using V12.Core.Interfaces.Renderer;
using V12.Core.UI;

namespace V12.Basic.Tools;

/// <summary>
/// A ray, its hit information and a beam visual. Put one on the player or a
/// hand and let tools and grabbers read <see cref="Hit"/> instead of casting
/// their own ray. Desktop uses the desktop camera; XR uses the right hand.
/// </summary>
[ComponentEntry("GAMEPLAY", "Laser", SortOrder = 16, Icon = "crosshairs", SingleInstance = true)]
public sealed class LaserComponent : ComponentBase
{
    /// <summary>Ray length in world units.</summary>
    public float Length { get; set; } = 6f;

    /// <summary>Beam radius in world units.</summary>
    public float Radius { get; set; } = 0.008f;

    public float ColorR { get; set; } = 0.35f;
    public float ColorG { get; set; } = 0.8f;
    public float ColorB { get; set; } = 1f;
    public float ColorA { get; set; } = 0.75f;

    public bool ShowBeam { get; set; } = true;
    public bool Enabled { get; set; } = true;

    /// <summary>Optional element name to use as the ray origin.</summary>
    public string OriginElementName { get; set; } = "";

    public bool UseCameraOnDesktop { get; set; } = true;
    public bool UseHandInXr { get; set; } = true;

    /// <summary>
    /// Also cast from the tracked left hand in XR and draw its beam. The
    /// right-hand ray stays the primary <see cref="Hit"/> (tools and grabbers
    /// keep their existing semantics); the left ray is exposed separately as
    /// <see cref="LeftHit"/>. Menus and dual-hand pointing can read both.
    /// </summary>
    public bool UseBothHandsInXr { get; set; }

    public override string Name => "Laser";
    public override string Description => "Ray, hit information and beam visual";

    /// <summary>The last ray result. Cleared when the laser is disabled.</summary>
    public ToolHit Hit { get; private set; }

    public bool HasHit => Hit.HasHit;
    public Vector3 Origin { get; private set; }
    public Vector3 Direction { get; private set; } = -Vector3.UnitZ;
    public Vector3 End { get; private set; }

    /// <summary>Left-hand ray result when <see cref="UseBothHandsInXr"/> is on
    /// and XR is active. Cleared otherwise. The primary <see cref="Hit"/> stays
    /// the right hand so single-hand tools and grabbers keep their behavior.</summary>
    public ToolHit LeftHit { get; private set; }
    public bool HasLeftHit => LeftHit.HasHit;
    public Vector3 LeftOrigin { get; private set; }
    public Vector3 LeftDirection { get; private set; } = -Vector3.UnitZ;
    public Vector3 LeftEnd { get; private set; }

    /// <summary>The transient beam element, for tests and debug UI.</summary>
    public IWorldElement? Beam => _beam;

    private GameRoot? _root;
    private IWorldElement? _owner;
    private IPhysicsBackend? _physics;
    private PhysicsBodyComponent? _playerBody;
    private IWorldElement? _leftHand;
    private IWorldElement? _rightHand;

    private IWorldElement? _beam;
    private MeshComponent? _beamMesh;
    private MaterialComponent? _beamMaterial;
    private IWorldElement? _leftBeam;
    private MeshComponent? _leftBeamMesh;
    private MaterialComponent? _leftBeamMaterial;

    private bool _hasXr;
    private float _rigScanTimer;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _root = GameRoot.Instance;
        _physics = _root?.PhysicsBackend;
        ResolveRig(force: true);
        CreateBeam();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        if (_beam != null)
        {
            _owner?.RemoveChild(_beam);
            _beam = null;
        }
        if (_leftBeam != null)
        {
            _owner?.RemoveChild(_leftBeam);
            _leftBeam = null;
        }

        _beamMesh = null;
        _beamMaterial = null;
        _leftBeamMesh = null;
        _leftBeamMaterial = null;
        _root = null;
        _owner = null;
        _physics = null;
        _playerBody = null;
        _leftHand = null;
        _rightHand = null;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (!_beamEnabled())
            return;

        _root ??= GameRoot.Instance;
        _physics ??= _root?.PhysicsBackend;

        _rigScanTimer -= deltaTime;
        if (_rigScanTimer <= 0f)
        {
            _rigScanTimer = 0.25f;
            ResolveRig(force: false);
        }

        var originElement = ResolveOrigin();
        if (originElement == null)
        {
            Hit = default;
            LeftHit = default;
            HideBeam(_beam);
            HideBeam(_leftBeam);
            return;
        }

        var (origin, direction, _) = ToolAim.PoseOf(originElement.WorldTransform);
        Origin = origin;
        Direction = direction;

        float length = MathF.Max(0.01f, Length);
        var end = origin + direction * length;
        Hit = Cast(origin, direction, length, ref end);
        End = end;

        UpdateBeam(_beam, _beamMesh, _beamMaterial, origin, end);

        // XR can carry a second laser on the left hand. It is a distinct ray
        // with its own beam; the primary Hit stays the right hand so existing
        // tools and grabbers keep one authoritative ray.
        if (UseBothHandsInXr && _hasXr && UseHandInXr && _leftHand != null &&
            !ReferenceEquals(_leftHand, originElement))
        {
            var (leftOrigin, leftDirection, _) = ToolAim.PoseOf(_leftHand.WorldTransform);
            LeftOrigin = leftOrigin;
            LeftDirection = leftDirection;
            var leftEnd = leftOrigin + leftDirection * length;
            LeftHit = Cast(leftOrigin, leftDirection, length, ref leftEnd);
            LeftEnd = leftEnd;

            EnsureLeftBeam();
            UpdateBeam(_leftBeam, _leftBeamMesh, _leftBeamMaterial, leftOrigin, leftEnd);
        }
        else
        {
            LeftHit = default;
            HideBeam(_leftBeam);
        }
    }

    private bool _beamEnabled()
    {
        if (!Enabled || _owner == null)
        {
            Hit = default;
            LeftHit = default;
            HideBeam(_beam);
            HideBeam(_leftBeam);
            return false;
        }

        return true;
    }

    private IWorldElement? ResolveOrigin()
    {
        if (!string.IsNullOrWhiteSpace(OriginElementName))
        {
            if (string.Equals(_owner?.Name, OriginElementName, StringComparison.Ordinal))
                return _owner;
            return _owner?.GetRoot().FindChildByNameRecursive(OriginElementName);
        }

        if (_hasXr && UseHandInXr)
        {
            if (_rightHand != null)
                return _rightHand;
            if (UseBothHandsInXr && _leftHand != null)
                return _leftHand;
        }

        if (!_hasXr && UseCameraOnDesktop && _owner != null)
            return ToolAim.FindCamera(_owner);

        return _owner;
    }

    private ToolHit Cast(Vector3 origin, Vector3 direction, float length, ref Vector3 end)
    {
        if (_physics == null)
            return default;

        var playerBody = _playerBody?.Body ?? _owner?.GetComponent<PhysicsBodyComponent>()?.Body;
        var start = origin;

        for (int attempt = 0; attempt < 4; attempt++)
        {
            var ray = new Ray { Origin = start, Direction = direction, MaxDistance = length };
            // Exclude the player's own capsule. It sits around the aim origin, so
            // without this the ray's first hit is always the player.
            if (!_physics.Raycast(ray, playerBody, out var hit) || hit.Body == null)
                return default;

            if (playerBody != null && ReferenceEquals(hit.Body, playerBody))
            {
                start += direction * 0.6f;
                continue;
            }

            var element = ToolAim.FindElementForBody(_root, hit.Body);
            end = hit.Point;

            return new ToolHit
            {
                HasHit = true,
                Element = element,
                Body = hit.Body,
                Point = hit.Point,
                Normal = hit.Normal,
                Distance = hit.Distance + Vector3.Distance(origin, start),
                Ray = ray,
            };
        }

        return default;
    }

    private void ResolveRig(bool force)
    {
        if (_owner == null)
            return;

        _hasXr = _root?.Registry.Get("XRTrackingService") != null;

        if (force || _rightHand == null)
            ToolAim.FindHands(_owner, out _leftHand, out _rightHand);

        if (force || _playerBody == null)
        {
            _playerBody = _owner.GetRoot()
                .FindChildByNameRecursive("PlayerBody")
                ?.GetComponent<PhysicsBodyComponent>();
        }
    }

    private void CreateBeam()
    {
        if (_owner == null || _beam != null)
            return;

        _beam = CreateBeamElement("LaserBeam", out _beamMesh, out _beamMaterial);
    }

    private void EnsureLeftBeam()
    {
        if (_owner == null || _leftBeam != null)
            return;

        _leftBeam = CreateBeamElement("LaserBeamLeft", out _leftBeamMesh, out _leftBeamMaterial);
    }

    private IWorldElement CreateBeamElement(
        string name, out MeshComponent mesh, out MaterialComponent material)
    {
        var beam = new Element(name);
        beam.AddComponent(new NonPersistentComponent());

        mesh = new MeshComponent
        {
            Name = "BeamMesh",
            Shape = MeshShape.Cylinder,
            Width = Radius * 2f,
            Height = 1f,
            Depth = Radius * 2f,
        };
        beam.AddComponent(mesh);
        beam.AddComponent(new MeshRendererComponent { MeshTargetName = "BeamMesh" });

        material = new MaterialComponent
        {
            R = ColorR,
            G = ColorG,
            B = ColorB,
            A = ColorA,
            Unlit = true,
            EmissionR = ColorR,
            EmissionG = ColorG,
            EmissionB = ColorB,
            EmissionEnergy = 1f,
        };
        beam.AddComponent(material);

        beam.Active = false;
        _owner!.AddChild(beam);
        return beam;
    }

    private void UpdateBeam(
        IWorldElement? beam, MeshComponent? mesh, MaterialComponent? material,
        Vector3 start, Vector3 end)
    {
        if (beam == null || mesh == null || material == null)
            return;

        var delta = end - start;
        float length = delta.Length();
        if (!ShowBeam || length < 1e-4f)
        {
            HideBeam(beam);
            return;
        }

        beam.Active = true;
        ApplyBeamStyle(mesh, material);

        var direction = Vector3.Normalize(delta);
        var rotation = ShortestArc(Vector3.UnitY, direction);
        var world = Matrix4x4.CreateScale(new Vector3(1f, length, 1f))
                  * Matrix4x4.CreateFromQuaternion(rotation)
                  * Matrix4x4.CreateTranslation(start + delta * 0.5f);

        var parent = _owner?.WorldTransform ?? Matrix4x4.Identity;
        if (!Matrix4x4.Invert(parent, out var inverse))
            inverse = Matrix4x4.Identity;

        var local = world * inverse;
        if (Matrix4x4.Decompose(local, out var scale, out var localRotation, out var localPosition))
            beam.LocalTransform = new TRS(localPosition, localRotation, scale);
    }

    private void ApplyBeamStyle(MeshComponent mesh, MaterialComponent material)
    {
        float width = MathF.Max(0.001f, Radius * 2f);
        if (MathF.Abs(mesh.Width - width) > 1e-4f)
        {
            mesh.Width = width;
            mesh.Depth = width;
        }

        if (MathF.Abs(material.R - ColorR) > 1e-4f) material.R = ColorR;
        if (MathF.Abs(material.G - ColorG) > 1e-4f) material.G = ColorG;
        if (MathF.Abs(material.B - ColorB) > 1e-4f) material.B = ColorB;
        if (MathF.Abs(material.A - ColorA) > 1e-4f) material.A = ColorA;

        if (MathF.Abs(material.EmissionR - ColorR) > 1e-4f) material.EmissionR = ColorR;
        if (MathF.Abs(material.EmissionG - ColorG) > 1e-4f) material.EmissionG = ColorG;
        if (MathF.Abs(material.EmissionB - ColorB) > 1e-4f) material.EmissionB = ColorB;
    }

    private static void HideBeam(IWorldElement? beam)
    {
        if (beam != null)
            beam.Active = false;
    }

    /// <summary>Shortest-arc rotation from one unit vector to another.</summary>
    private static Quaternion ShortestArc(Vector3 from, Vector3 to)
    {
        from = Vector3.Normalize(from);
        to = Vector3.Normalize(to);

        float dot = Vector3.Dot(from, to);
        if (dot > 0.999999f)
            return Quaternion.Identity;

        if (dot < -0.999999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.LengthSquared() < 1e-6f)
                axis = Vector3.Cross(Vector3.UnitZ, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }

        var cross = Vector3.Cross(from, to);
        var q = new Quaternion(cross.X, cross.Y, cross.Z, 1f + dot);
        return Quaternion.Normalize(q);
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Laser");
        inspector.Float("Length", () => Length, v => Length = v);
        inspector.Float("Radius", () => Radius, v => Radius = v);
        inspector.Float("Red", () => ColorR, v => ColorR = v);
        inspector.Float("Green", () => ColorG, v => ColorG = v);
        inspector.Float("Blue", () => ColorB, v => ColorB = v);
        inspector.Float("Alpha", () => ColorA, v => ColorA = v);
        inspector.Bool("Show Beam", () => ShowBeam, v => ShowBeam = v);
        inspector.Bool("Enabled", () => Enabled, v => Enabled = v);
        inspector.String("Origin Element", () => OriginElementName, v => OriginElementName = v);
        inspector.Bool("Camera On Desktop", () => UseCameraOnDesktop, v => UseCameraOnDesktop = v);
        inspector.Bool("Hand In XR", () => UseHandInXr, v => UseHandInXr = v);
        inspector.Bool("Both Hands In XR", () => UseBothHandsInXr, v => UseBothHandsInXr = v);
        inspector.ReadOnly("Hit", Hit.HasHit ? Hit.Element?.Name ?? "(body)" : "(none)");
        inspector.ReadOnly("Left Hit", LeftHit.HasHit ? LeftHit.Element?.Name ?? "(body)" : "(none)");
    }
}
