using System;
using System.Numerics;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Input;
using UIButton = V12.Components.UI.ButtonComponent;

namespace V12.Basic.UI
{
    /// <summary>
    /// A controller- and touch-friendly on-screen keyboard built from ordinary
    /// V12 UI elements.
    ///
    /// Attach it to an element inside a screen-space overlay canvas. The panel
    /// can be moved by dragging its title bar, minimised to that bar, and
    /// expanded again. Key presses are sent as normal <see cref="InputEvent"/>
    /// characters and key edges, so the focused Paper text field receives them
    /// without the keyboard knowing which control it is typing into.
    ///
    /// The component is intentionally generic: games can use it for a console
    /// name entry, while an editor can use it for inspector fields when the
    /// player has no hardware keyboard.
    /// </summary>
    [ComponentEntry("UI", "On-Screen Keyboard", SortOrder = 69, Icon = "keyboard")]
    public sealed class OnScreenKeyboardComponent : ComponentBase
    {
        public override string Name => "On-Screen Keyboard";
        public override string Description => "Draggable Paper keyboard for controller and touch text entry";

        private static readonly string[] LetterRows =
        {
            "1234567890",
            "QWERTYUIOP",
            "ASDFGHJKL",
            "ZXCVBNM",
        };

        private static readonly string[] SymbolRows =
        {
            "!@#$%^&*()",
            "-_=+[]{};:",
            "'\",.<>/?|",
        };

        private InputService? _input;
        private Element? _panel;
        private Element? _titleBar;
        private Element? _body;
        private RectComponent? _panelRect;
        private LabelComponent? _hint;
        private bool _built;
        private bool _buildQueued;
        private bool _dirty;
        private bool _dragging;
        private Vector2 _dragOffset;
        private InputKey? _releaseKey;
        private int _releaseFrames;

        public bool StartOpen { get; set; }
        public bool IsOpen { get; private set; }
        public bool IsMinimized { get; private set; }
        public bool Shifted { get; private set; }
        public bool Symbols { get; private set; }

        public float PanelWidth { get; set; } = 470f;
        public float PanelHeight { get; set; } = 220f;
        public float KeyWidth { get; set; } = 32f;
        public float KeyHeight { get; set; } = 28f;
        public float OffsetX { get; set; } = 70f;
        public float OffsetY { get; set; } = 70f;

        public string PanelColor { get; set; } = "#17191DF2";
        public string TitleColor { get; set; } = "#222731";
        public string BorderColor { get; set; } = "#393E47";
        public string KeyColor { get; set; } = "#2D313B";
        public string KeySelectedColor { get; set; } = "#3E3326";

        /// <summary>The last text target can set a short hint, for example
        /// "Editing: Name". The keyboard itself does not need it.</summary>
        public string Hint { get; set; } = "Sends to the focused text field";

        public override void OnAttach(IWorldElement owner)
        {
            base.OnAttach(owner);
            var root = GameRoot.Instance;
            _input = root?.Registry.Get<InputService>();
            root?.Registry.RegisterOrReplace("OnScreenKeyboard", this);
            if (StartOpen)
                Open();
        }

        public override void OnDetach(IWorldElement owner)
        {
            var root = GameRoot.Instance;
            if (root?.Registry.Get<OnScreenKeyboardComponent>("OnScreenKeyboard") == this)
                root.Registry.Unregister("OnScreenKeyboard");
            base.OnDetach(owner);
        }

        public void Open()
        {
            EnsureBuilt();
            IsOpen = true;
            if (_panel != null) _panel.Active = true;
            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        public void Close()
        {
            IsOpen = false;
            if (_panel != null) _panel.Active = false;
            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        public void Toggle()
        {
            if (IsOpen) Close();
            else Open();
        }

        public void ToggleMinimize()
        {
            IsMinimized = !IsMinimized;
            ApplyMinimized();
        }

        public void ToggleShift()
        {
            Shifted = !Shifted;
            _dirty = true;
        }

        public void ToggleSymbols()
        {
            Symbols = !Symbols;
            Shifted = false;
            _dirty = true;
        }

        public override void Update(float deltaTime)
        {
            if (_input == null)
                _input = GameRoot.Instance?.Registry.Get<InputService>();

            EnsureBuilt();

            if (_releaseKey is { } releaseKey && _input != null)
            {
                if (_releaseFrames <= 0)
                {
                    _input.SendEvent(new InputEvent
                    {
                        Type = InputEventType.ButtonUp,
                        Name = releaseKey.ToString(),
                        Key = releaseKey,
                        Value = 0f,
                        IsPressed = false,
                    });
                    _releaseKey = null;
                }
                else
                {
                    _releaseFrames--;
                }
            }

            if (_input == null || _panelRect == null || _titleBar == null)
                return;

            if (_dirty)
            {
                _dirty = false;
                QueueRebuild();
            }

            UpdateDrag();
        }

        private void UpdateDrag()
        {
            if (!IsOpen || _input == null || _panelRect == null) return;

            var snapshot = _input.GetSnapshot();
            var pointer = snapshot.MousePosition;
            float x = _panelRect.OffsetX;
            float y = _panelRect.OffsetY;
            float titleWidth = MathF.Max(40f, PanelWidth - 78f);

            if (snapshot.LeftDown)
            {
                if (!_dragging &&
                    pointer.X >= x && pointer.X <= x + titleWidth &&
                    pointer.Y >= y && pointer.Y <= y + 28f)
                {
                    _dragging = true;
                    _dragOffset = new Vector2(pointer.X - x, pointer.Y - y);
                }

                if (_dragging)
                {
                    _panelRect.OffsetX = MathF.Max(0f, pointer.X - _dragOffset.X);
                    _panelRect.OffsetY = MathF.Max(0f, pointer.Y - _dragOffset.Y);
                    GameRoot.Instance?.MarkUiDirty();
                    GameRoot.Instance?.MarkRenderDirty();
                }
            }
            else
            {
                _dragging = false;
            }
        }

        private void SendCharacter(char c)
        {
            if (_input == null || c == '\0') return;
            _input.SendEvent(new InputEvent
            {
                Type = InputEventType.Char,
                Character = c,
            });
        }

        private void SendKey(InputKey key)
        {
            if (_input == null) return;
            _input.SendEvent(new InputEvent
            {
                Type = InputEventType.ButtonDown,
                Name = key.ToString(),
                Key = key,
                Value = 1f,
                IsPressed = true,
            });
            _releaseKey = key;
            _releaseFrames = 1;
        }

        private void EnsureBuilt()
        {
            if (_built || _buildQueued || Owner == null)
                return;

            var world = GameRoot.Instance?.GetWorldForElement(Owner);
            if (world == null)
            {
                Build();
                return;
            }

            _buildQueued = true;
            world.EnqueueAfterUpdate(() =>
            {
                _buildQueued = false;
                Build();
            });
        }

        private void Build()
        {
            if (_built || Owner == null)
                return;

            var panel = new Element("OnScreenKeyboard");
            _panelRect = new RectComponent
            {
                Absolute = true,
                Width = PanelWidth,
                Height = PanelHeight,
                OffsetX = OffsetX,
                OffsetY = OffsetY,
                BackgroundColor = PanelColor,
                BorderColor = BorderColor,
                BorderWidth = 1f,
                CornerRadius = 6f,
            };
            panel.AddComponent(_panelRect);

            var column = new Element("KeyboardColumn");
            column.AddComponent(new VLayoutComponent { Spacing = 2f, Padding = 4f });
            column.AddComponent(new LayoutElementComponent
            {
                PreferredWidth = PanelWidth,
                MinWidth = PanelWidth,
                PreferredHeight = PanelHeight,
                MinHeight = PanelHeight,
            });

            _titleBar = new Element("KeyboardTitle");
            _titleBar.AddComponent(new RectComponent
            {
                Height = 28f,
                BackgroundColor = TitleColor,
                CornerRadius = 4f,
            });
            _titleBar.AddComponent(new LayoutElementComponent
            {
                PreferredHeight = 28f,
                MinHeight = 28f,
            });

            var titleRow = new Element("KeyboardTitleRow");
            titleRow.AddComponent(new HLayoutComponent { Spacing = 6f, Padding = 8f });
            titleRow.AddComponent(new LayoutElementComponent
            {
                PreferredHeight = 28f,
                MinHeight = 28f,
                FlexibleWidth = 1f,
            });

            var title = new LabelComponent("Keyboard") { FontSize = 12f };
            var titleElement = new Element("KeyboardTitleLabel");
            titleElement.AddComponent(title);
            titleElement.AddComponent(new UIStyleComponent { Flat = true, StyleHint = "strong" });
            titleElement.AddComponent(new LayoutElementComponent { FlexibleWidth = 1f });
            titleRow.AddChild(titleElement);

            titleRow.AddChild(Key("_", ToggleMinimize, 28f));
            titleRow.AddChild(Key("X", Close, 28f));
            _titleBar.AddChild(titleRow);
            column.AddChild(_titleBar);

            _body = new Element("KeyboardBody");
            _body.AddComponent(new VLayoutComponent { Spacing = 3f, Padding = 0f });
            _body.AddComponent(new LayoutElementComponent
            {
                FlexibleWidth = 1f,
                FlexibleHeight = 1f,
            });

            _hint = new LabelComponent(Hint) { FontSize = 10f };
            var hintElement = new Element("KeyboardHint");
            hintElement.AddComponent(_hint);
            hintElement.AddComponent(new UIStyleComponent { Flat = true, StyleHint = "muted" });
            _body.AddChild(hintElement);

            RebuildBody();

            column.AddChild(_body);
            panel.AddChild(column);
            panel.Active = IsOpen || StartOpen;
            Owner.AddChild(panel);

            _panel = panel;
            _built = true;
            IsOpen = panel.Active;
            ApplyMinimized();
        }

        private void RebuildBody()
        {
            if (_body == null) return;

            // Keep the hint; clear every row after it.
            for (int i = _body.Children.Count - 1; i >= 1; i--)
                _body.RemoveChild(_body.Children[i]);

            var rows = Symbols ? SymbolRows : LetterRows;
            for (int r = 0; r < rows.Length; r++)
            {
                var row = Row();
                string keys = rows[r];

                if (!Symbols && r == 3)
                    row.AddChild(Key("Shift", ToggleShift, 52f, Shifted));

                foreach (char c in keys)
                {
                    char captured = c;
                    string label = !Symbols && Shifted ? char.ToUpperInvariant(c).ToString() : c.ToString();
                    row.AddChild(Key(label, () => SendCharacter(
                        !Symbols && Shifted ? char.ToUpperInvariant(captured) : captured)));
                }

                if (!Symbols && r == 3)
                    row.AddChild(Key("<-", () => SendKey(InputKey.Back), 44f));
                else if (Symbols && r == 2)
                    row.AddChild(Key("<-", () => SendKey(InputKey.Back), 44f));

                _body.AddChild(row);
            }

            var bottom = Row();
            bottom.AddChild(Key(Symbols ? "ABC" : "?!&", ToggleSymbols, 46f));
            bottom.AddChild(Key("Space", () => SendCharacter(' '), 150f));

            if (Symbols)
                bottom.AddChild(Key("Shift", ToggleShift, 54f, Shifted));

            bottom.AddChild(Key("Enter", () => SendKey(InputKey.Enter), 60f));
            _body.AddChild(bottom);

            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        private Element Row()
        {
            var row = new Element("KeyboardRow");
            row.AddComponent(new HLayoutComponent { Spacing = 4f, Padding = 0f });
            row.AddComponent(new LayoutElementComponent { PreferredHeight = KeyHeight, MinHeight = KeyHeight });
            return row;
        }

        private Element Key(string label, Action action, float width = 0f, bool selected = false)
        {
            var element = new Element("KeyboardKey");
            var button = new UIButton(label, action);
            element.AddComponent(button);
            element.AddComponent(new UIStyleComponent
            {
                Flat = false,
                StyleHint = selected ? "selected" : "ghost",
            });
            element.AddComponent(new LayoutElementComponent
            {
                PreferredWidth = width > 0f ? width : KeyWidth,
                MinWidth = width > 0f ? width : KeyWidth,
                PreferredHeight = KeyHeight,
                MinHeight = KeyHeight,
            });
            return element;
        }

        private void ApplyMinimized()
        {
            if (_panelRect == null || _body == null) return;
            _body.Active = !IsMinimized;
            _panelRect.Height = IsMinimized ? 32f : PanelHeight;
            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        private void QueueRebuild()
        {
            if (!_built)
            {
                EnsureBuilt();
                return;
            }

            if (Owner == null)
            {
                RebuildBody();
                return;
            }

            var world = GameRoot.Instance?.GetWorldForElement(Owner);
            if (world == null)
                RebuildBody();
            else
                world.EnqueueAfterUpdate(RebuildBody);
        }
    }
}
