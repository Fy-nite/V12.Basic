using System;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using V12.Core.UI;

namespace V12.Basic.Tools;

/// <summary>
/// The composition root for one equipped tool. It owns one <see cref="ITool"/>
/// (the same way a player rig owns one motion mode), feeds it the laser hit and
/// binds the primary/secondary/use actions. Tools are plain objects; assign one
/// with <see cref="SetTool"/> or provide a <see cref="ToolId"/> and let a
/// registered <see cref="ToolFactory"/> build it.
/// </summary>
[ComponentEntry("GAMEPLAY", "Tool", SortOrder = 17, Icon = "screwdriver-wrench", SingleInstance = true)]
public sealed class ToolComponent : ComponentBase
{
    private InputActionMap? _actions;
    private InputService? _input;
    private GameRoot? _root;
    private IWorldElement? _owner;
    private LaserComponent? _laser;
    private ITool? _tool;
    private float _laserScanTimer;

    /// <summary>Factory id used when no tool is assigned in code.</summary>
    public string ToolId { get; set; } = "";

    /// <summary>Disable to keep the tool entered but stop ticking it.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>Disable to let another system own the mouse/hand buttons.</summary>
    public bool InputEnabled { get; set; } = true;

    public override string Name => "Tool";
    public override string Description => "Holds one active tool and feeds it the laser";

    public ITool? Tool => _tool;
    public LaserComponent? Laser => _laser;
    public bool HasTool => _tool != null;

    public event Action<ToolComponent, ITool?>? ToolChanged;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        _root = GameRoot.Instance;
        _input = _root?.Registry.Get<InputService>();
        BindInput();
        ResolveLaser(force: true);

        if (_tool == null && CreateFromId() is { } created)
            SetTool(created);
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        var context = MakeContext(0f);
        _tool?.Exit(context);

        if (_actions != null && _input != null)
            _actions.Detach(_input);

        _actions = null;
        _input = null;
        _root = null;
        _owner = null;
        _laser = null;
        _tool = null;

        base.OnDetach(worldElement);
    }

    /// <summary>Replace the active tool, exiting the old one first.</summary>
    public void SetTool(ITool? tool)
    {
        if (ReferenceEquals(tool, _tool))
            return;

        var context = MakeContext(0f);
        if (_root != null)
            _tool?.Exit(context);

        _tool = tool;

        if (_root != null)
            _tool?.Enter(context);

        try { ToolChanged?.Invoke(this, _tool); } catch { }
    }

    /// <summary>Build <see cref="ToolId"/> through the registered factory.</summary>
    public void ReloadTool()
    {
        if (string.IsNullOrWhiteSpace(ToolId))
            return;

        SetTool(CreateFromId());
    }

    private ITool? CreateFromId()
    {
        if (string.IsNullOrWhiteSpace(ToolId))
            return null;

        return _root?.Registry.Get<ToolFactory>()?.Create(ToolId);
    }

    private void BindInput()
    {
        if (_input == null)
            return;

        var actions = new InputActionMap { Name = "Tool" };

        actions.BindButton("ToolPrimary", "mouse_left");
        actions.AddButton("ToolPrimary", GamepadButton.RightShoulder);
        actions.AddButton("ToolPrimary", "xr_right_trigger_click");
        actions.AddButton("ToolPrimary", "xr_left_trigger_click");

        actions.BindButton("ToolSecondary", "mouse_right");
        actions.AddButton("ToolSecondary", GamepadButton.LeftShoulder);
        actions.AddButton("ToolSecondary", "xr_right_grip_click");
        actions.AddButton("ToolSecondary", "xr_left_grip_click");

        actions.BindButton("ToolUse", InputKey.E);
        actions.AddButton("ToolUse", GamepadButton.Y);
        actions.AddButton("ToolUse", "xr_right_primary_click");
        actions.AddButton("ToolUse", "xr_left_primary_click");

        actions.BindButton("ToolRedo", InputKey.R);
        actions.AddButton("ToolRedo", GamepadButton.X);
        // The XR face buttons (B/Y) stay free for the game: EcoVR uses them to
        // open its radial menu at the hand that pressed them.

        actions.Attach(_input);
        _actions = actions;
    }

    public override void Update(float deltaTime)
    {
        if (!Enabled || _owner == null)
            return;

        _actions?.Update(deltaTime);

        _laserScanTimer -= deltaTime;
        if (_laserScanTimer <= 0f)
        {
            _laserScanTimer = 0.25f;
            ResolveLaser(force: false);
        }

        var context = MakeContext(deltaTime);
        _tool?.Tick(context, deltaTime);

        if (!InputEnabled || _actions == null || _tool == null)
            return;

        if (_actions.GetButtonDown("ToolPrimary")) _tool.Primary(context);
        if (_actions.GetButtonDown("ToolSecondary")) _tool.Secondary(context);
        if (_actions.GetButtonDown("ToolUse")) _tool.Use(context);
        if (_actions.GetButtonDown("ToolRedo")) _tool.Redo(context);
    }

    private void ResolveLaser(bool force)
    {
        if (_owner == null)
            return;

        if (force || _laser == null)
        {
            _laser = _owner.GetComponent<LaserComponent>()
                ?? _owner.FindChildByNameRecursive("Laser")?.GetComponent<LaserComponent>();
        }
    }

    private ToolContext MakeContext(float deltaTime)
    {
        if (_owner == null || _root == null)
            return default;

        return new ToolContext(
            _root,
            _owner,
            this,
            _laser,
            _laser?.Hit ?? default,
            deltaTime,
            _actions?.GetButton("ToolPrimary") == true,
            _actions?.GetButton("ToolSecondary") == true,
            _actions?.GetButton("ToolUse") == true);
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Tool");
        inspector.ReadOnly("Active", _tool?.Name ?? "(none)");
        inspector.String("Tool Id", () => ToolId, v => ToolId = v);
        inspector.Bool("Enabled", () => Enabled, v => Enabled = v);
        inspector.Bool("Input Enabled", () => InputEnabled, v => InputEnabled = v);
        inspector.ReadOnly("Laser", _laser != null);
        inspector.Button("Reload Tool", ReloadTool);
        inspector.Button("Clear Tool", () => SetTool(null));
    }
}
