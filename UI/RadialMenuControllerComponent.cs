using System;
using System.Collections.Generic;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;

namespace V12.Basic.UI
{
    /// <summary>Which stick aims a <see cref="RadialMenuControllerComponent"/>.</summary>
    public enum RadialMenuStick
    {
        Left,
        Right,
    }

    /// <summary>How a pad opens a <see cref="RadialMenuControllerComponent"/>.</summary>
    public enum RadialMenuOpenMode
    {
        /// <summary>Hold both configured bumpers at once.</summary>
        BumperCombo,

        /// <summary>Hold one button, e.g. LB for a left wheel and RB for a right.</summary>
        SingleButton,

        /// <summary>The pad never opens the menu; game code does.</summary>
        None,
    }

    /// <summary>
    /// Optional gamepad driver for any <see cref="IRadialMenu"/>.
    ///
    /// Hold the trigger to open the wheel, move the configured stick to choose
    /// a sector, and release the trigger to confirm. <see cref="OpenMode"/> is
    /// either a two-bumper combo or a single button, so two menus can sit on
    /// opposite sides: LB opening a left wheel with <see cref="RadialMenuStick.Left"/>,
    /// RB opening a right wheel with <see cref="RadialMenuStick.Right"/>.
    /// A programmatically opened menu can be confirmed with the face button
    /// instead. Menus used in a 3D world can leave this component off entirely
    /// and drive the menu from game code.
    /// </summary>
    [ComponentEntry("UI", "Radial Menu Controller", SortOrder = 70, Icon = "gamepad")]
    public sealed class RadialMenuControllerComponent : ComponentBase
    {
        public override string Name => "Radial Menu Controller";
        public override string Description => "Optional gamepad input for a radial menu";

        private readonly HashSet<(int Device, GamepadButton Button)> _previousButtons = new();

        private InputService? _input;
        private IRadialMenu? _menu;
        private int _device = -1;
        private float _holdTime;
        private bool _comboOpened;
        private bool _suppressUntilRelease;
        private bool _wasOpen;

        /// <summary>Input source. Resolved from the registry when attached if null.</summary>
        public InputService? Input { get; set; }

        /// <summary>Menu to drive. Resolved from the same element when attached if null.</summary>
        public IRadialMenu? Menu { get; set; }

        public RadialMenuOpenMode OpenMode { get; set; } = RadialMenuOpenMode.BumperCombo;

        /// <summary>Button used when <see cref="OpenMode"/> is SingleButton.</summary>
        public GamepadButton OpenButton { get; set; } = GamepadButton.LeftShoulder;

        /// <summary>Stick that aims the menu. Pair a left wheel with the left
        /// stick and a right wheel with the right stick.</summary>
        public RadialMenuStick Stick { get; set; } = RadialMenuStick.Left;

        public GamepadButton HoldButtonA { get; set; } = GamepadButton.LeftShoulder;
        public GamepadButton HoldButtonB { get; set; } = GamepadButton.RightShoulder;
        public GamepadButton ConfirmButton { get; set; } = GamepadButton.A;
        public GamepadButton CancelButton { get; set; } = GamepadButton.B;

        public float OpenDelay { get; set; } = 0.14f;
        public float StickDeadzone { get; set; } = 0.35f;

        public override void OnAttach(IWorldElement owner)
        {
            base.OnAttach(owner);
            _input ??= Input ?? GameRoot.Instance?.Registry.Get<InputService>();
            _menu ??= Menu ?? owner.GetComponent<RadialMenuComponent>();
        }

        public override void Update(float deltaTime)
        {
            _input ??= Input ?? GameRoot.Instance?.Registry.Get<InputService>();
            _menu ??= Menu ?? Owner?.GetComponent<RadialMenuComponent>();

            if (_input == null || _menu == null)
                return;

            var pads = _input.GetPadStates();
            bool wasOpen = _wasOpen;
            bool isOpen = _menu.IsOpen;

            // The menu can close from its own Confirm/Cancel or from game code.
            // If the trigger is still held after a held-open confirm, wait for
            // the release before allowing the same hold to re-open it.
            if (wasOpen && !isOpen && _comboOpened && AnyTriggerHeld(pads))
                _suppressUntilRelease = true;

            if (isOpen && !wasOpen)
            {
                // Opened by game code: A confirms, bumpers do not.
                _wasOpen = true;
                _comboOpened = false;
                _device = _input.LastPadDevice;
            }
            else if (!isOpen)
            {
                _wasOpen = false;
                _comboOpened = false;
            }

            if (isOpen)
                UpdateOpen(pads);
            else
                UpdateClosed(pads, deltaTime);

            TrackButtons(pads);
        }

        private void UpdateClosed(IReadOnlyList<PadInputState> pads, float deltaTime)
        {
            if (OpenMode == RadialMenuOpenMode.None || _menu == null || _menu.ItemCount == 0)
                return;

            // Two menus share one pad; only one should be open at a time.
            if (RadialMenuComponent.IsAnyOpen && !_menu.IsOpen)
            {
                _holdTime = 0f;
                return;
            }

            if (_suppressUntilRelease)
            {
                if (!AnyTriggerHeld(pads))
                    _suppressUntilRelease = false;
                _holdTime = 0f;
                return;
            }

            PadInputState? source = null;
            foreach (var pad in pads)
            {
                if (IsTriggerHeld(pad))
                {
                    source = pad;
                    break;
                }
            }

            if (source == null)
            {
                _holdTime = 0f;
                return;
            }

            _holdTime += Math.Clamp(deltaTime, 0f, 0.1f);
            if (_holdTime < Math.Max(OpenDelay, 0.01f))
                return;

            _holdTime = 0f;
            _device = source.Device;
            _comboOpened = true;
            _wasOpen = true;
            _menu.Open();
        }

        private void UpdateOpen(IReadOnlyList<PadInputState> pads)
        {
            if (_menu == null)
                return;

            PadInputState? pad = null;
            if (_device >= 0)
            {
                foreach (var candidate in pads)
                {
                    if (candidate.Device != _device) continue;
                    pad = candidate;
                    break;
                }
            }

            if (pad == null && pads.Count > 0)
                pad = pads[0];
            if (pad == null)
            {
                // A menu opened by game code can stay open with no pad attached.
                // Only close when the pad that owned a combo disappears.
                if (_device >= 0 || pads.Count > 0)
                    _menu.Close();
                return;
            }

            if (IsButtonDown(pad, CancelButton))
            {
                _menu.Cancel();
                return;
            }

            if (IsButtonDown(pad, ConfirmButton) && !_comboOpened)
            {
                _menu.Confirm();
                return;
            }

            if (_comboOpened && !IsTriggerHeld(pad))
            {
                _menu.Confirm();
                return;
            }

            var xAxis = Stick == RadialMenuStick.Right ? GamepadAxis.RightX : GamepadAxis.LeftX;
            var yAxis = Stick == RadialMenuStick.Right ? GamepadAxis.RightY : GamepadAxis.LeftY;
            int index = RadialMenuComponent.ResolveIndex(
                pad.GetAxis(xAxis),
                pad.GetAxis(yAxis),
                _menu.ItemCount,
                StickDeadzone);
            if (index >= 0 && index != _menu.SelectedIndex)
                _menu.SelectedIndex = index;
        }

        private bool IsButtonDown(PadInputState pad, GamepadButton button)
            => pad.IsDown(button) && !_previousButtons.Contains((pad.Device, button));

        private bool IsTriggerHeld(PadInputState pad)
            => OpenMode switch
            {
                RadialMenuOpenMode.BumperCombo => pad.IsDown(HoldButtonA) && pad.IsDown(HoldButtonB),
                RadialMenuOpenMode.SingleButton => pad.IsDown(OpenButton),
                _ => false,
            };

        private bool AnyTriggerHeld(IReadOnlyList<PadInputState> pads)
        {
            foreach (var pad in pads)
                if (IsTriggerHeld(pad))
                    return true;
            return false;
        }

        private void TrackButtons(IReadOnlyList<PadInputState> pads)
        {
            _previousButtons.Clear();
            foreach (var pad in pads)
            {
                foreach (var button in pad.Buttons)
                    _previousButtons.Add((pad.Device, button));
            }
        }
    }
}
