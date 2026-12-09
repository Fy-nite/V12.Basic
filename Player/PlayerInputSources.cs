using System;
using System.Numerics;
using V12.Core.Input;

namespace V12.Basic.Player;

/// <summary>Binds the usual desktop actions and feeds them as intent.</summary>
public sealed class DesktopInputSource : IPlayerInputSource
{
    private InputActionMap? _actions;

    public string Name => "desktop";

    /// <summary>Radians of look per pixel of mouse travel.</summary>
    public float MouseSensitivity { get; set; } = 0.0024f;

    /// <summary>
    /// Extra scale for the arrow-key look axes. The rig's look speed is the main
    /// knob; keep this at 1 unless keys should differ from a stick.
    /// </summary>
    public float KeyLookSpeed { get; set; } = 1f;

    /// <summary>Analog trigger travel ignored as resting noise.</summary>
    public float TriggerDeadzone { get; set; } = 0.3f;

    /// <summary>Stick travel ignored as resting noise for movement.</summary>
    public float MoveDeadzone { get; set; } = 0.2f;

    /// <summary>Stick travel ignored as resting noise for look.</summary>
    public float LookDeadzone { get; set; } = 0.2f;

    private bool _jumpAxisWasDown;

    private static float Deadzone(float value, float deadzone) =>
        MathF.Abs(value) < MathF.Max(0.001f, deadzone) ? 0f : value;

    public void Sample(in PlayerContext context, ref PlayerIntent intent)
    {
        if (_actions is null)
        {
            if (context.Root.Registry.Get<InputService>() is not { } input)
                return;

            _actions = new InputActionMap { Name = "PlayerRigDesktop" };
            _actions.BindAxis("MoveX", InputKey.D, InputKey.A);
            _actions.BindAxis("MoveZ", InputKey.W, InputKey.S);
            // Godot's stick Y is positive down; the rig's forward is positive,
            // so the gamepad contribution is applied after the keyboard value.
            _actions.BindAxis("PadMoveX", GamepadAxis.LeftX);
            _actions.BindAxis("PadMoveZ", GamepadAxis.LeftY);

            _actions.BindButton("Jump", InputKey.Space);
            _actions.AddButton("Jump", GamepadButton.A);
            // Some clamp controllers do not expose their face buttons in the
            // current HID mode; the stick clicks are reported reliably.
            _actions.AddButton("Jump", GamepadButton.LeftStick);
            _actions.AddButton("Jump", GamepadButton.RightStick);
            // The NovaV2 host also publishes the legacy named jump event for
            // controllers whose A button is translated through the keyboard map.
            _actions.AddButton("Jump", "jump");
            _actions.BindAxis("JumpAxis", GamepadAxis.TriggerLeft);
            _actions.BindButton("Sprint", InputKey.LeftShift);
            _actions.AddButton("Sprint", GamepadButton.LeftShoulder);
            _actions.BindButton("Grab", "mouse_left");
            _actions.AddButton("Grab", GamepadButton.X);
            _actions.AddButton("Grab", GamepadButton.RightStick);
            _actions.BindButton("Interact", GamepadButton.Y);
            _actions.BindAxis("GrabAxis", GamepadAxis.TriggerRight);
            _actions.BindAxis("InteractAxis", GamepadAxis.TriggerLeft);

            _actions.BindAxis("LookX", InputKey.Right, InputKey.Left);
            _actions.BindAxis("LookY", InputKey.Down, InputKey.Up);
            _actions.BindAxis("PadLookX", GamepadAxis.RightX);
            _actions.BindAxis("PadLookY", GamepadAxis.RightY);
            _actions.BindDeltaAxis("MouseLookX", "mouse_dx", "");
            _actions.BindDeltaAxis("MouseLookY", "mouse_dy", "");
            _actions.Attach(input);
        }

        _actions.Update(context.DeltaTime);

        float padMoveX = Deadzone(_actions.GetAxis("PadMoveX"), MoveDeadzone);
        float padMoveZ = Deadzone(_actions.GetAxis("PadMoveZ"), MoveDeadzone);
        intent.Move = new Vector2(
            _actions.GetAxis("MoveX") + padMoveX,
            _actions.GetAxis("MoveZ") - padMoveZ);

        float padLookX = Deadzone(_actions.GetAxis("PadLookX"), LookDeadzone);
        float padLookY = Deadzone(_actions.GetAxis("PadLookY"), LookDeadzone);

        // Keys are a rate; the mouse reports travel and is already a delta.
        intent.Look = new Vector2(
            (_actions.GetAxis("LookX") + padLookX) * KeyLookSpeed,
            (_actions.GetAxis("LookY") + padLookY) * KeyLookSpeed);
        intent.LookDelta = new Vector2(
            _actions.GetAxis("MouseLookX") * MouseSensitivity,
            _actions.GetAxis("MouseLookY") * MouseSensitivity);

        float triggerDeadzone = Math.Clamp(TriggerDeadzone, 0.01f, 0.95f);
        bool jumpAxisDown = _actions.GetAxis("JumpAxis") > triggerDeadzone;
        bool jumpAxisEdge = jumpAxisDown && !_jumpAxisWasDown;
        _jumpAxisWasDown = jumpAxisDown;

        intent.Jump = _actions.GetButtonDown("Jump") || jumpAxisEdge;
        intent.Sprint = _actions.GetButton("Sprint");
        intent.Grab = _actions.GetButton("Grab") ||
                      _actions.GetAxis("GrabAxis") > triggerDeadzone;
        intent.Interact = _actions.GetButton("Interact") ||
                          _actions.GetAxis("InteractAxis") > triggerDeadzone;
    }
}

/// <summary>Binds the XR controller actions the host publishes as <c>xr_*</c> events.</summary>
public sealed class XrInputSource : IPlayerInputSource
{
    private InputActionMap? _actions;

    public string Name => "xr";

    /// <summary>Stick rest noise ignored by the turn axis. Some controllers report
    /// 0.15-0.2 at rest, which yaws the rig if the threshold is too low.</summary>
    public float TurnDeadzone { get; set; } = 0.22f;

    public void Sample(in PlayerContext context, ref PlayerIntent intent)
    {
        if (_actions is null)
        {
            if (context.Root.Registry.Get<InputService>() is not { } input)
                return;

            _actions = new InputActionMap { Name = "PlayerRigXR" };
            _actions.BindAxis("MoveX", "xr_left_stick_x", "");
            _actions.BindAxis("MoveZ", "xr_left_stick_y", "");
            _actions.BindAxis("TurnX", "xr_right_stick_x", "");
            // Right primary is A on Quest; left is X. Bind both, right first to
            // match the old motor, so either hand can jump.
            _actions.BindButton("Jump", "xr_right_primary_click");
            _actions.AddButton("Jump", "xr_left_primary_click");
            _actions.BindButton("Sprint", "xr_left_grip_click");
            _actions.BindButton("Grab", "xr_right_grip_click");
            _actions.BindButton("Interact", "xr_right_trigger_click");
            _actions.Attach(input);
        }

        _actions.Update(context.DeltaTime);

        intent.Move = new Vector2(_actions.GetAxis("MoveX"), _actions.GetAxis("MoveZ"));
        intent.Look = new Vector2(SmoothTurn(_actions.GetAxis("TurnX")), 0f);
        intent.Jump = _actions.GetButtonDown("Jump");
        intent.Sprint = _actions.GetButton("Sprint");
        intent.Grab = _actions.GetButton("Grab");
        intent.Interact = _actions.GetButton("Interact");
    }

    /// <summary>
    /// Normalises the part of the stick above the deadzone, so the turn starts
    /// gently and still reaches full speed at the edge. The rig applies the
    /// actual rate.
    /// </summary>
    private float SmoothTurn(float axis)
    {
        float magnitude = MathF.Abs(axis);
        if (magnitude <= TurnDeadzone)
            return 0f;

        float scaled = (magnitude - TurnDeadzone) / MathF.Max(0.01f, 1f - TurnDeadzone);
        return MathF.Sign(axis) * scaled;
    }
}

/// <summary>
/// Picks the XR controllers when the host reports tracking, otherwise the
/// keyboard and mouse. This is still one exclusive source: it never samples both
/// at once, so a desktop key cannot move a pawn while the headset is driving it.
/// </summary>
public sealed class AutoInputSource : IPlayerInputSource
{
    private readonly XrInputSource _xr = new();
    private readonly DesktopInputSource _desktop = new();

    public string Name => IsXr ? "auto:xr" : "auto:desktop";

    /// <summary>True when the last sample used the XR controllers.</summary>
    public bool IsXr { get; private set; }

    /// <summary>Right-stick rest noise ignored by the smooth turn.</summary>
    public float TurnDeadzone
    {
        get => _xr.TurnDeadzone;
        set => _xr.TurnDeadzone = value;
    }

    /// <summary>Mouse look sensitivity, forwarded to the desktop source.</summary>
    public float MouseSensitivity
    {
        get => _desktop.MouseSensitivity;
        set => _desktop.MouseSensitivity = value;
    }

    /// <summary>Registry key the host publishes while headset tracking is live.</summary>
    public string TrackingServiceKey { get; set; } = "XRTrackingService";

    public bool XrAvailable(in PlayerContext context)
        => context.Root.Registry.Get(TrackingServiceKey) != null;

    public void Sample(in PlayerContext context, ref PlayerIntent intent)
    {
        IsXr = XrAvailable(context);
        if (IsXr)
            _xr.Sample(context, ref intent);
        else
            _desktop.Sample(context, ref intent);
    }
}
