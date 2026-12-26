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
        private static int _visibleMenus;
        private bool _visibleCounted;

        /// <summary>True while any radial menu is open. Input add-ons use it so a
        /// second hold does not open a different wheel on top.</summary>
        public static bool IsAnyOpen => _openMenus > 0;

        /// <summary>True while any radial menu is on screen, including its close
        /// animation. Input handlers use it so the click that confirms a sector
        /// does not also reach the tool or grabber under the pointer.</summary>
        public static bool AnyVisible => _visibleMenus > 0;

        public override string Name => "Radial Menu";
        public override string Description => "Reusable radial menu with no built-in input";

        private readonly List<RadialMenuItem> _items = new();
        private readonly List<Element> _itemElements = new();
        private readonly List<RectComponent> _itemRects = new();
        private readonly List<LabelComponent> _itemLabels = new();
        private readonly List<HLayoutComponent> _itemRowLayouts = new();
        private readonly List<LayoutElementComponent> _itemRowSizes = new();
        private readonly List<IconComponent?> _itemIcons = new();
        private readonly List<LayoutElementComponent?> _itemIconSizes = new();

        private bool _built;
        private bool _buildQueued;
        private bool _itemsDirty = true;
        private bool _openRequested;

        private Element? _root;
        private RectComponent? _rootRect;
        private Element? _itemRoot;
        private RectComponent? _itemRootRect;
        private PieMenuComponent? _pie;
        private Element? _centre;
        private RectComponent? _centreRect;
        private LayoutElementComponent? _centreLayout;
        private VLayoutComponent? _centreColumnLayout;
        private LabelComponent? _centreTitle;
        private LabelComponent? _centreHint;

        private float _animScale = 1f;
        private float _animFrom = 1f;
        private float _animTo = 1f;
        private float _animT = 1f;
        private float _animDuration;
        private bool _animating;
        private bool _animClosing;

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

        // ── Open/close scale animation ───────────────────────────────────────
        /// <summary>Scale the wheel (and its contents) in and out when it opens
        /// and closes. Disable for a hard cut.</summary>
        public bool AnimateScale { get; set; } = true;
        public float OpenAnimationDuration { get; set; } = 0.18f;
        public float CloseAnimationDuration { get; set; } = 0.14f;
        /// <summary>Scale the wheel grows from when opening.</summary>
        public float OpenStartScale { get; set; } = 0.72f;
        /// <summary>Scale the wheel shrinks to when closing.</summary>
        public float CloseEndScale { get; set; } = 0.72f;

        public bool IsOpen { get; private set; }

        /// <summary>True while the menu is on screen, including the short
        /// close animation after <see cref="IsOpen"/> turns false.</summary>
        public bool IsVisible => _root?.Active == true;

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
            SetRootActive(true);

            if (AnimateScale && OpenAnimationDuration > 0.001f)
            {
                // Continue from the current scale if this interrupts a close.
                _animFrom = _animating && _animClosing
                    ? Math.Clamp(_animScale, 0.05f, 1f)
                    : Math.Clamp(OpenStartScale, 0.05f, 1f);
                _animTo = 1f;
                _animT = 0f;
                _animDuration = OpenAnimationDuration;
                _animating = true;
                _animClosing = false;
                _animScale = _animFrom;
            }
            else
            {
                _animating = false;
                _animClosing = false;
                _animScale = 1f;
            }

            ApplyLayoutScale(_animScale);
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
            if (ReferenceEquals(ActiveMenu, this)) ActiveMenu = null;

            if (_root != null)
            {
                if (AnimateScale && CloseAnimationDuration > 0.001f)
                {
                    _animFrom = Math.Clamp(_animScale, 0.05f, 1f);
                    _animTo = Math.Clamp(CloseEndScale, 0.05f, 1f);
                    _animT = 0f;
                    _animDuration = CloseAnimationDuration;
                    _animating = true;
                    _animClosing = true;
                    ApplyLayoutScale(_animScale);
                }
                else
                {
                    _animating = false;
                    _animClosing = false;
                    _animScale = 1f;
                    ApplyLayoutScale(1f);
                    SetRootActive(false);
                }
            }

            Closed?.Invoke();
            GameRoot.Instance?.MarkUiDirty();
            GameRoot.Instance?.MarkRenderDirty();
        }

        void IRadialMenu.Close() => Close();

        /// <summary>Shows/hides the built tree and keeps <see cref="AnyVisible"/>
        /// in lockstep with the root's active state (including the close
        /// animation).</summary>
        private void SetRootActive(bool active)
        {
            if (_root == null)
                return;

            _root.Active = active;
            if (active && !_visibleCounted)
            {
                _visibleCounted = true;
                _visibleMenus++;
            }
            else if (!active && _visibleCounted)
            {
                _visibleCounted = false;
                _visibleMenus = Math.Max(0, _visibleMenus - 1);
            }
        }

        public override void OnDetach(IWorldElement worldElement)
        {
            // A menu torn down while open must not leave the static "any wheel
            // is open/visible" counters latched for the rest of the session.
            if (IsOpen)
            {
                IsOpen = false;
                _openMenus = Math.Max(0, _openMenus - 1);
                if (ReferenceEquals(ActiveMenu, this))
                    ActiveMenu = null;
            }

            SetRootActive(false);
            base.OnDetach(worldElement);
        }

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
            // Build lazily: SetItems/Open queue the build, so style properties
            // set before the menu is first used (PieStyle, RingSize, colours)
            // are the ones the tree is built with. Building on the first frame
            // would bake in the defaults and ignore any later styling.
            if (!_built)
            {
                if (_items.Count > 0)
                    EnsureBuilt();
                return;
            }

            // Keep _itemsDirty set until RebuildItems actually runs; clearing it
            // here made the queued rebuild skip itself when SetItems was called
            // during the update pass.
            if (_itemsDirty)
                QueueRebuild();

            if (_animating)
            {
                float dt = Math.Clamp(deltaTime, 0f, 0.1f);
                _animT = _animDuration > 0.001f ? MathF.Min(1f, _animT + dt / _animDuration) : 1f;
                // Logarithmic ease-out: most of the size change happens right
                // away and then settles smoothly, so opening and closing both
                // feel snappy instead of creeping in and out.
                float eased = _animT >= 1f
                    ? 1f
                    : MathF.Log(1f + 9f * _animT) / MathF.Log(10f);
                _animScale = _animFrom + (_animTo - _animFrom) * eased;
                ApplyLayoutScale(_animScale);
                GameRoot.Instance?.MarkUiDirty();
                GameRoot.Instance?.MarkRenderDirty();

                if (_animT >= 1f)
                {
                    _animating = false;
                    if (_animClosing)
                    {
                        _animClosing = false;
                        _animScale = 1f;
                        SetRootActive(false);
                    }
                    else
                    {
                        _animScale = 1f;
                        ApplyLayoutScale(1f);
                    }
                    GameRoot.Instance?.MarkUiDirty();
                    GameRoot.Instance?.MarkRenderDirty();
                }
            }
        }

        // The authored style constants (150x48 centre, 16px icons, 8/9px padding,
        // 6px item corners) are sized for the default 340 ring. Larger wheels —
        // e.g. a high-resolution world canvas in VR — scale those constants with
        // the ring so only RingSize and the font/item properties need scaling.
        private const float AuthoredRingSize = 340f;

        /// <summary>
        /// Resize/reposition the built tree for the current animation scale.
        /// Everything is expressed as a fraction of the authored layout, so the
        /// wheel shrinks and grows around its centre with the text and slices
        /// keeping their proportions.
        /// </summary>
        private void ApplyLayoutScale(float scale)
        {
            if (_root == null || _rootRect == null) return;
            scale = Math.Clamp(scale, 0.02f, 2f);
            float ring = RingSize * scale;
            float half = ring * 0.5f;
            float density = RingSize / AuthoredRingSize;

            _rootRect.Width = ring;
            _rootRect.Height = ring;
            _rootRect.CornerRadius = ring * 0.5f;
            if (_rootRect.Absolute)
            {
                // In a fixed world canvas, keep the authored centre fixed too.
                _rootRect.OffsetX = OffsetX + (RingSize - ring) * 0.5f;
                _rootRect.OffsetY = OffsetY + (RingSize - ring) * 0.5f;
            }

            if (_itemRootRect != null)
            {
                _itemRootRect.Width = ring;
                _itemRootRect.Height = ring;
            }

            if (_centre != null && _centreRect != null)
            {
                float cw = 150f * density * scale;
                float ch = 48f * density * scale;
                _centreRect.Width = cw;
                _centreRect.Height = ch;
                _centreRect.OffsetX = (ring - cw) * 0.5f;
                _centreRect.OffsetY = (ring - ch) * 0.5f;
                if (_centreLayout != null)
                {
                    _centreLayout.PreferredWidth = cw;
                    _centreLayout.MinWidth = cw;
                    _centreLayout.PreferredHeight = ch;
                    _centreLayout.MinHeight = ch;
                }
                if (_centreColumnLayout != null)
                    _centreColumnLayout.Spacing = 1f * density * scale;
                if (_centreTitle != null)
                    _centreTitle.FontSize = CentreTitleFontSize * scale;
                if (_centreHint != null)
                    _centreHint.FontSize = CentreHintFontSize * scale;
            }

            if (_pie != null)
            {
                _pie.Width = ring;
                _pie.Height = ring;
                _pie.OffsetX = 0f;
                _pie.OffsetY = 0f;
                _pie.CornerRadius = PieSliceCornerRadius * scale;
                _pie.BorderWidth = PieBorderWidth * scale;
                _pie.SelectedBorderWidth = PieSelectedBorderWidth * scale;
            }

            int count = _itemRects.Count;
            float itemW = ItemWidth * scale;
            float itemH = ItemHeight * scale;
            float radius = PieStyle ? half * PieLabelRadius : RingRadius * scale;
            for (int i = 0; i < count; i++)
            {
                float angle = (-90f + i * (360f / Math.Max(1, count))) * (MathF.PI / 180f);
                float cx = half + MathF.Cos(angle) * radius;
                float cy = half + MathF.Sin(angle) * radius;

                var rect = _itemRects[i];
                rect.Width = itemW;
                rect.Height = itemH;
                rect.OffsetX = cx - itemW * 0.5f;
                rect.OffsetY = cy - itemH * 0.5f;
                rect.CornerRadius = 6f * density * scale;

                if (i < _itemRowLayouts.Count)
                {
                    _itemRowLayouts[i].Spacing = 8f * density * scale;
                    _itemRowLayouts[i].Padding = 9f * density * scale;
                }
                if (i < _itemRowSizes.Count)
                {
                    var size = _itemRowSizes[i];
                    size.PreferredWidth = itemW;
                    size.MinWidth = itemW;
                    size.PreferredHeight = itemH;
                    size.MinHeight = itemH;
                }
                if (i < _itemLabels.Count)
                    _itemLabels[i].FontSize = ItemFontSize * scale;
                if (i < _itemIcons.Count && _itemIcons[i] is { } icon)
                    icon.Size = 16f * density * scale;
                if (i < _itemIconSizes.Count && _itemIconSizes[i] is { } iconSize)
                {
                    iconSize.PreferredWidth = 16f * density * scale;
                    iconSize.MinWidth = 16f * density * scale;
                }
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
            _rootRect = new RectComponent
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
                root.AddComponent(_rootRect);
                root.AddComponent(new UIStyleComponent { Anchor = "center" });
            }
            else
            {
                _rootRect.Absolute = true;
                _rootRect.OffsetX = OffsetX;
                _rootRect.OffsetY = OffsetY;
                root.AddComponent(_rootRect);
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

            float centreDensity = RingSize / AuthoredRingSize;
            float centreWidth = 150f * centreDensity;
            float centreHeight = 48f * centreDensity;

            _centre = new Element("RadialCentre");
            _centreRect = new RectComponent
            {
                Absolute = true,
                Width = centreWidth,
                Height = centreHeight,
                OffsetX = (RingSize - centreWidth) * 0.5f,
                OffsetY = (RingSize - centreHeight) * 0.5f,
                BackgroundColor = "#00000000",
            };
            _centre.AddComponent(_centreRect);

            var centreColumn = new Element("RadialCentreColumn");
            _centreColumnLayout = new VLayoutComponent { Spacing = 1f * centreDensity, Padding = 0f };
            centreColumn.AddComponent(_centreColumnLayout);
            _centreLayout = new LayoutElementComponent
            {
                PreferredWidth = centreWidth,
                MinWidth = centreWidth,
                PreferredHeight = centreHeight,
                MinHeight = centreHeight,
            };
            centreColumn.AddComponent(_centreLayout);
            // Center the title/hint pair inside the pie hole.
            centreColumn.AddComponent(new UIStyleComponent { Anchor = "center" });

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

            _centre.AddChild(centreColumn);
            root.AddChild(_centre);

            _itemRoot = new Element("RadialItems");
            if (!PieStyle)
            {
                // The label plane only needs a box in pill mode; in pie mode it
                // must stay invisible to the pointer so sector clicks land.
                _itemRootRect = new RectComponent
                {
                    Width = RingSize,
                    Height = RingSize,
                    BackgroundColor = "#00000000",
                };
                _itemRoot.AddComponent(_itemRootRect);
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
            _itemRowLayouts.Clear();
            _itemRowSizes.Clear();
            _itemIcons.Clear();
            _itemIconSizes.Clear();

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
                ApplyLayoutScale(_animScale);
                ApplySelection();
                return;
            }

            for (int i = 0; i < count; i++)
            {
                int index = i;
                var item = new Element($"RadialItem{i}");
                var rect = new RectComponent
                {
                    Absolute = true,
                    Width = ItemWidth,
                    Height = ItemHeight,
                    BackgroundColor = ItemBackgroundColor,
                    BorderColor = ItemBorderColor,
                    BorderWidth = 1f,
                    CornerRadius = 6f,
                    OnClick = () => ConfirmIndex(index),
                };
                item.AddComponent(rect);

                var row = new Element($"RadialItemRow{i}");
                var rowLayout = new HLayoutComponent { Spacing = 8f, Padding = 9f };
                row.AddComponent(rowLayout);
                var rowSize = new LayoutElementComponent
                {
                    PreferredWidth = ItemWidth,
                    MinWidth = ItemWidth,
                    PreferredHeight = ItemHeight,
                    MinHeight = ItemHeight,
                };
                row.AddComponent(rowSize);
                // Center the label (and icon, if any) in the slice's item box.
                row.AddComponent(new UIStyleComponent { Anchor = "center" });

                IconComponent? iconComp = null;
                LayoutElementComponent? iconSize = null;
                if (!string.IsNullOrWhiteSpace(_items[i].Icon))
                {
                    var icon = new Element($"RadialItemIcon{i}");
                    iconComp = new IconComponent
                    {
                        Icon = _items[i].Icon,
                        Size = 16f,
                    };
                    icon.AddComponent(iconComp);
                    iconSize = new LayoutElementComponent { PreferredWidth = 16f, MinWidth = 16f };
                    icon.AddComponent(iconSize);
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
                _itemRowLayouts.Add(rowLayout);
                _itemRowSizes.Add(rowSize);
                _itemIcons.Add(iconComp);
                _itemIconSizes.Add(iconSize);
            }

            _itemsDirty = false;
            SelectedIndex = ClampIndex(SelectedIndex);
            ApplyLayoutScale(_animScale);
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
