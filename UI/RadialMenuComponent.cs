using System;
using System.Collections.Generic;
using V12.Components;
using V12.Components.UI;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Basic.UI
{
    /// <summary>One selectable sector in a <see cref="RadialMenuComponent"/>.</summary>
    public sealed class RadialMenuItem
    {
        public RadialMenuItem()
        {
        }

        public RadialMenuItem(string label, Action? action, string icon = "", string hint = "")
        {
            Label = label ?? string.Empty;
            Action = action;
            Icon = icon ?? string.Empty;
            Hint = hint ?? string.Empty;
        }

        /// <summary>Text shown in the sector and in the centre readout.</summary>
        public string Label { get; set; } = string.Empty;

        /// <summary>Optional <c>v12://</c> icon path.</summary>
        public string Icon { get; set; } = string.Empty;

        /// <summary>Optional second line shown in the centre readout.</summary>
        public string Hint { get; set; } = string.Empty;

        /// <summary>Optional slice colour override, e.g. <c>#C9973F</c>. Empty uses
        /// the menu's slice palette.</summary>
        public string Color { get; set; } = string.Empty;

        /// <summary>Invoked when the item is confirmed.</summary>
        [MongoDB.Bson.Serialization.Attributes.BsonIgnore]
        public Action? Action { get; set; }

        public bool Enabled { get; set; } = true;
    }

    /// <summary>
    /// A radial menu built from ordinary V12 UI elements. It owns only its items,
    /// selection, open state and visual tree. It has no controller, keyboard or
    /// pointer code, so it works equally well as a screen-space editor wheel or a
    /// world-space wheel inside a 3D canvas.
    ///
    /// Use <see cref="RadialMenuControllerComponent"/> when a gamepad should drive
    /// it, or call <see cref="Open"/>, <see cref="SelectedIndex"/> and
    /// <see cref="Confirm"/> from game code.
    /// </summary>
    [ComponentEntry("UI", "Radial Menu", SortOrder = 68, Icon = "circle-dot")]
    public class RadialMenuComponent : ComponentBase, IRadialMenu
    {
        /// <summary>The most recently opened menu, if any. This is presentation
        /// state, not input state; an editor can use it to pause its own bindings.</summary>
        public static RadialMenuComponent? ActiveMenu { get; private set; }

        private static int _openMenus;

        /// <summary>True while any radial menu is open. Input add-ons use it so a
        /// second hold does not open a different wheel on top.</summary>
        public static bool IsAnyOpen => _openMenus > 0;

        public override string Name => "Radial Menu";
        public override string Description => "Reusable radial menu with no built-in input";

        private readonly List<RadialMenuItem> _items = new();
        private readonly List<Element> _itemElements = new();
        private readonly List<RectComponent> _itemRects = new();
        private readonly List<LabelComponent> _itemLabels = new();

        private bool _built;
        private bool _buildQueued;
        private bool _itemsDirty = true;
        private bool _openRequested;

        private Element? _root;
        private Element? _itemRoot;
        private PieMenuComponent? _pie;
        private LabelComponent? _centreTitle;
        private LabelComponent? _centreHint;

        public IReadOnlyList<RadialMenuItem> Items => _items;

        /// <summary>Centre the wheel in its owner. Set false when the owner is a
        /// world-space canvas and the canvas transform should place it.</summary>
        public bool CenterOnOwner { get; set; }

        /// <summary>Offset inside the owner when <see cref="CenterOnOwner"/> is false.</summary>
        public float OffsetX { get; set; }
        public float OffsetY { get; set; }

        public float RingSize { get; set; } = 520f;
        public float RingRadius { get; set; } = 158f;
        public float ItemWidth { get; set; } = 154f;
        public float ItemHeight { get; set; } = 38f;
        public float ItemFontSize { get; set; } = 12.5f;
        public float CentreTitleFontSize { get; set; } = 15f;
        public float CentreHintFontSize { get; set; } = 11f;

        public string BackgroundColor { get; set; } = "#17191DEB";
        public string BorderColor { get; set; } = "#393E47";
        public string SelectedBackgroundColor { get; set; } = "#2C3E4A";
        public string SelectedBorderColor { get; set; } = "#73B7DC";
        public string ItemBackgroundColor { get; set; } = "#00000000";
        public string ItemBorderColor { get; set; } = "#00000000";

        // ── Pie layout ───────────────────────────────────────────────────────
        /// <summary>Draw the items as sectors of a pie chart instead of a ring of
        /// pills. The centre readout sits in the pie's hole.</summary>
        public bool PieStyle { get; set; }

        /// <summary>Empty space between sectors, in degrees.</summary>
        public float PieSliceGapDegrees { get; set; } = 3.5f;

        /// <summary>Corner rounding inside each sector, in pixels. Values at or
        /// above the sector thickness give fully rounded, pill-shaped caps.</summary>
        public float PieSliceCornerRadius { get; set; } = 18f;

        /// <summary>Hole radius as a fraction of the pie's outer radius.</summary>
        public float PieInnerRadius { get; set; } = 0.42f;

        /// <summary>Outer radius as a fraction of the menu radius. Below 1 leaves
        /// a rim between the sectors and the menu's circular edge.</summary>
        public float PieOuterRadius { get; set; } = 0.94f;

        /// <summary>Where item labels sit, as a fraction of the menu radius.</summary>
        public float PieLabelRadius { get; set; } = 0.72f;

        public string PieSliceColor { get; set; } = "#242A33";
        /// <summary>Optional second slice tone, alternated for contrast.</summary>
        public string PieAlternateColor { get; set; } = "";
        public string PieSelectedColor { get; set; } = "#3C3524";
        public string PieBorderColor { get; set; } = "#00000000";
        public float PieBorderWidth { get; set; }

        /// <summary>Extra outline around the selected slice. Empty draws none.</summary>
        public string PieSelectedBorderColor { get; set; } = "";
        public float PieSelectedBorderWidth { get; set; }

        public bool IsOpen { get; private set; }
        public int SelectedIndex { get; private set; }
        public int ItemCount => _items.Count;

        /// <summary>Raised after the selection is confirmed. The item action runs first.</summary>
        public event Action<int, RadialMenuItem>? Selected;

        /// <summary>Raised whenever the menu closes, for any reason.</summary>
        public event Action? Closed;

        public void SetItems(params RadialMenuItem[] items)
        {
            _items.Clear();
            if (items != null)
                _items.AddRange(items);
            _itemsDirty = true;
            QueueRebuild();
        }

        public void ClearItems()
        {
            _items.Clear();
            _itemsDirty = true;
            QueueRebuild();
        }

        public void Open()
        {
            if (IsOpen || _items.Count == 0) return;

            EnsureBuilt();
            if (_root == null)
            {
                // The tree is built after the current update; remember the
                // request so a game can open the menu on its first frame.
                _openRequested = true;
                return;
            }

            _openRequested = false;
            IsOpen = true;
            _openMenus++;
            ActiveMenu = this;
            SelectedIndex = ClampIndex(SelectedIndex);
            _root.Active = true;
            ApplySelection();
            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        void IRadialMenu.Open() => Open();

        public void Close()
        {
            _openRequested = false;
            if (!IsOpen) return;
            IsOpen = false;
            _openMenus = Math.Max(0, _openMenus - 1);
            if (_root != null) _root.Active = false;
            if (ReferenceEquals(ActiveMenu, this)) ActiveMenu = null;
            Closed?.Invoke();
            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        void IRadialMenu.Close() => Close();

        public void Confirm()
        {
            if (!IsOpen) return;
            ConfirmIndex(SelectedIndex);
        }

        void IRadialMenu.Confirm() => Confirm();

        public void Cancel()
        {
            if (!IsOpen) return;
            Close();
        }

        void IRadialMenu.Cancel() => Cancel();

        public void SetSelectedIndex(int index)
        {
            SelectedIndex = ClampIndex(index);
            ApplySelection();
            GameRoot.Instance?.MarkRenderDirty();
        }

        int IRadialMenu.SelectedIndex
        {
            get => SelectedIndex;
            set => SetSelectedIndex(value);
        }

        public override void Update(float deltaTime)
        {
            EnsureBuilt();
            if (_itemsDirty)
            {
                _itemsDirty = false;
                QueueRebuild();
            }
        }

        private void ConfirmIndex(int index)
        {
            if (!IsOpen) return;
            index = ClampIndex(index);
            var item = _items[index];
            SelectedIndex = index;
            ApplySelection();

            Close();

            if (!item.Enabled) return;
            try { item.Action?.Invoke(); } catch { /* item callbacks are host code */ }
            Selected?.Invoke(index, item);
        }

        private void ApplySelection()
        {
            for (int i = 0; i < _itemRects.Count; i++)
            {
                bool selected = i == SelectedIndex && i < _items.Count;
                var rect = _itemRects[i];
                rect.BackgroundColor = selected ? SelectedBackgroundColor : ItemBackgroundColor;
                rect.BorderColor = selected ? SelectedBorderColor : ItemBorderColor;

                if (i < _itemLabels.Count)
                    _itemLabels[i].Text = i < _items.Count ? _items[i].Label : string.Empty;
            }

            if (_centreTitle != null)
                _centreTitle.Text = _items.Count > SelectedIndex ? _items[SelectedIndex].Label : string.Empty;
            if (_centreHint != null)
                _centreHint.Text = _items.Count > SelectedIndex ? _items[SelectedIndex].Hint : string.Empty;

            _pie?.SetSelected(SelectedIndex);
            GameRoot.Instance?.MarkUiDirty();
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

            var root = new Element("RadialMenu");
            var rootRect = new RectComponent
            {
                Width = RingSize,
                Height = RingSize,
                BackgroundColor = BackgroundColor,
                BorderColor = BorderColor,
                BorderWidth = 1f,
                CornerRadius = RingSize * 0.5f,
            };
            if (CenterOnOwner)
            {
                root.AddComponent(rootRect);
                root.AddComponent(new UIStyleComponent { Anchor = "center" });
            }
            else
            {
                rootRect.Absolute = true;
                rootRect.OffsetX = OffsetX;
                rootRect.OffsetY = OffsetY;
                root.AddComponent(rootRect);
            }

            if (PieStyle)
            {
                _pie = new PieMenuComponent
                {
                    Width = RingSize,
                    Height = RingSize,
                    Absolute = true,
                    OffsetX = 0f,
                    OffsetY = 0f,
                    StartAngleDegrees = -90f,
                    GapDegrees = PieSliceGapDegrees,
                    CornerRadius = PieSliceCornerRadius,
                    InnerRadius = PieInnerRadius,
                    OuterRadius = PieOuterRadius,
                    SliceColor = PieSliceColor,
                    SelectedColor = PieSelectedColor,
                    BorderColor = PieBorderColor,
                    BorderWidth = PieBorderWidth,
                    SelectedBorderColor = PieSelectedBorderColor,
                    SelectedBorderWidth = PieSelectedBorderWidth,
                    SliceClicked = ConfirmIndex,
                };
                var pieElement = new Element("RadialPie");
                pieElement.AddComponent(_pie);
                root.AddChild(pieElement);
            }

            var centre = new Element("RadialCentre");
            centre.AddComponent(new RectComponent
            {
                Absolute = true,
                Width = 150f,
                Height = 48f,
                OffsetX = (RingSize - 150f) * 0.5f,
                OffsetY = (RingSize - 48f) * 0.5f,
                BackgroundColor = "#00000000",
            });

            var centreColumn = new Element("RadialCentreColumn");
            centreColumn.AddComponent(new VLayoutComponent { Spacing = 1f, Padding = 0f });
            centreColumn.AddComponent(new LayoutElementComponent
            {
                PreferredWidth = 150f,
                MinWidth = 150f,
                PreferredHeight = 48f,
                MinHeight = 48f,
            });

            _centreTitle = new LabelComponent(string.Empty) { FontSize = CentreTitleFontSize };
            var title = new Element("RadialCentreTitle");
            title.AddComponent(_centreTitle);
            title.AddComponent(new UIStyleComponent { Flat = true, StyleHint = "strong" });
            centreColumn.AddChild(title);

            _centreHint = new LabelComponent(string.Empty) { FontSize = CentreHintFontSize };
            var hint = new Element("RadialCentreHint");
            hint.AddComponent(_centreHint);
            hint.AddComponent(new UIStyleComponent { Flat = true, StyleHint = "muted" });
            centreColumn.AddChild(hint);

            centre.AddChild(centreColumn);
            root.AddChild(centre);

            _itemRoot = new Element("RadialItems");
            if (!PieStyle)
            {
                // The label plane only needs a box in pill mode; in pie mode it
                // must stay invisible to the pointer so sector clicks land.
                _itemRoot.AddComponent(new RectComponent
                {
                    Width = RingSize,
                    Height = RingSize,
                    BackgroundColor = "#00000000",
                });
            }
            root.AddChild(_itemRoot);

            root.Active = false;
            Owner.AddChild(root);
            _root = root;
            _built = true;
            RebuildItems();

            if (_openRequested)
            {
                _openRequested = false;
                Open();
            }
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
                RebuildItems();
                return;
            }

            var world = GameRoot.Instance?.GetWorldForElement(Owner);
            if (world == null)
            {
                RebuildItems();
                return;
            }

            world.EnqueueAfterUpdate(RebuildItems);
        }

        private void RebuildItems()
        {
            if (_itemRoot == null || _itemsDirty == false)
            {
                ApplySelection();
                return;
            }

            foreach (var child in _itemRoot.Children.ToArray())
                _itemRoot.RemoveChild(child);

            _itemElements.Clear();
            _itemRects.Clear();
            _itemLabels.Clear();

            int count = _items.Count;
            if (_pie != null)
            {
                var colors = new List<string>(count);
                for (int i = 0; i < count; i++)
                {
                    string itemColor = _items[i].Color;
                    if (!string.IsNullOrWhiteSpace(itemColor))
                        colors.Add(itemColor);
                    else if (i % 2 == 1 && !string.IsNullOrWhiteSpace(PieAlternateColor))
                        colors.Add(PieAlternateColor);
                    else
                        colors.Add(PieSliceColor);
                }
                _pie.SetSlices(colors);
                _pie.SetSelected(SelectedIndex);
            }

            if (count == 0)
            {
                _itemsDirty = false;
                ApplySelection();
                return;
            }

            float centre = RingSize * 0.5f;
            float radius = PieStyle ? RingSize * 0.5f * PieLabelRadius : RingRadius;
            for (int i = 0; i < count; i++)
            {
                float angle = (-90f + i * (360f / count)) * (MathF.PI / 180f);
                float cx = centre + MathF.Cos(angle) * radius;
                float cy = centre + MathF.Sin(angle) * radius;

                int index = i;
                var item = new Element($"RadialItem{i}");
                var rect = new RectComponent
                {
                    Absolute = true,
                    Width = ItemWidth,
                    Height = ItemHeight,
                    OffsetX = cx - ItemWidth * 0.5f,
                    OffsetY = cy - ItemHeight * 0.5f,
                    BackgroundColor = ItemBackgroundColor,
                    BorderColor = ItemBorderColor,
                    BorderWidth = 1f,
                    CornerRadius = 6f,
                    OnClick = () => ConfirmIndex(index),
                };
                item.AddComponent(rect);

                var row = new Element($"RadialItemRow{i}");
                row.AddComponent(new HLayoutComponent { Spacing = 8f, Padding = 9f });
                row.AddComponent(new LayoutElementComponent
                {
                    PreferredWidth = ItemWidth,
                    MinWidth = ItemWidth,
                    PreferredHeight = ItemHeight,
                    MinHeight = ItemHeight,
                });

                if (!string.IsNullOrWhiteSpace(_items[i].Icon))
                {
                    var icon = new Element($"RadialItemIcon{i}");
                    icon.AddComponent(new IconComponent
                    {
                        Icon = _items[i].Icon,
                        Size = 16f,
                    });
                    icon.AddComponent(new LayoutElementComponent { PreferredWidth = 16f, MinWidth = 16f });
                    row.AddChild(icon);
                }

                var label = new LabelComponent(_items[i].Label) { FontSize = ItemFontSize };
                var labelElement = new Element($"RadialItemLabel{i}");
                labelElement.AddComponent(label);
                labelElement.AddComponent(new UIStyleComponent { Flat = true, StyleHint = "strong" });
                row.AddChild(labelElement);

                item.AddChild(row);
                _itemRoot.AddChild(item);

                _itemElements.Add(item);
                _itemRects.Add(rect);
                _itemLabels.Add(label);
            }

            _itemsDirty = false;
            SelectedIndex = ClampIndex(SelectedIndex);
            ApplySelection();
            GameRoot.Instance?.MarkRenderDirty();
        }

        /// <summary>
        /// Map a left-stick vector to a sector. Item zero sits at the top and the
        /// numbering runs clockwise. Returns -1 while the stick is inside the
        /// deadzone. Godot's stick Y is positive down.
        /// </summary>
        public static int ResolveIndex(float x, float y, int count, float deadzone)
        {
            if (count <= 0)
                return -1;

            if (x * x + y * y < deadzone * deadzone)
                return -1;

            float degrees = MathF.Atan2(y, x) * (180f / MathF.PI);
            float fromTop = (degrees + 90f + 360f) % 360f;
            return (int)MathF.Round(fromTop / (360f / count)) % count;
        }

        private int ClampIndex(int index)
            => _items.Count == 0 ? 0 : Math.Clamp(index, 0, _items.Count - 1);
    }
}
