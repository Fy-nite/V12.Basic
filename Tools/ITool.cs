using System.Numerics;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Physics;

namespace V12.Basic.Tools;

/// <summary>
/// One ray hit shared by the laser, tools and the grabber. It carries the
/// element and body as well as the geometric hit, so a tool never re-raycasts
/// to find out what it is pointing at.
/// </summary>
public readonly struct ToolHit
{
    public bool HasHit { get; init; }
    public IWorldElement? Element { get; init; }
    public IPhysicsBody? Body { get; init; }
    public Vector3 Point { get; init; }
    public Vector3 Normal { get; init; }
    public float Distance { get; init; }
    public Ray Ray { get; init; }

    public T? GetComponent<T>() where T : class, IComponent
        => Element is { } element && element.GetComponent<T>() is { } component
            ? component
            : null;
}

/// <summary>
/// Everything a tool may read without touching the world directly. Tools are
/// plain objects, not components; the <see cref="ToolComponent"/> owns one and
/// feeds it this context, the same way a player rig owns one motion mode.
/// </summary>
public readonly struct ToolContext
{
    public ToolContext(
        GameRoot root,
        IWorldElement owner,
        ToolComponent? tool,
        LaserComponent? laser,
        ToolHit hit,
        float deltaTime,
        bool primaryHeld,
        bool secondaryHeld,
        bool useHeld)
    {
        Root = root;
        Owner = owner;
        Tool = tool;
        Laser = laser;
        Hit = hit;
        DeltaTime = deltaTime;
        PrimaryHeld = primaryHeld;
        SecondaryHeld = secondaryHeld;
        UseHeld = useHeld;
    }

    public GameRoot Root { get; }
    public IWorldElement Owner { get; }
    public ToolComponent? Tool { get; }
    public LaserComponent? Laser { get; }
    public ToolHit Hit { get; }
    public float DeltaTime { get; }

    /// <summary>True while the primary action is held, for drag-style tools.</summary>
    public bool PrimaryHeld { get; }
    public bool SecondaryHeld { get; }
    public bool UseHeld { get; }
}

/// <summary>
/// An exclusive equipped behaviour: a world editor, a spawn brush, a paint
/// brush, a grab tool. <see cref="Enter"/>, <see cref="Tick"/> and
/// <see cref="Exit"/> mirror <c>IPlayerMotionMode</c>; the action methods are
/// edge-triggered, and <see cref="ToolContext.PrimaryHeld"/> covers drags.
/// </summary>
public interface ITool
{
    string Name { get; }

    void Enter(in ToolContext context);

    void Tick(in ToolContext context, float deltaTime);

    void Exit(in ToolContext context);

    void Primary(in ToolContext context);

    void Secondary(in ToolContext context);

    void Use(in ToolContext context);

    /// <summary>
    /// Redo the last undone action. Most tools have no redo stack; the default
    /// is a no-op so a tool only opts in when it owns history.
    /// </summary>
    void Redo(in ToolContext context) { }
}
