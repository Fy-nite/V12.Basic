using System;
using V12.Basic.Variables;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Launcher;

public enum MediaKind
{
    Floppy,
    Cartridge,
    Disc,
    Tape,
    Holo,
}

/// <summary>
/// The data carried by a physical media item. A floppy, cartridge or disc is a
/// normal grabbable element with this component; the drive reads it through a
/// <see cref="DynamicVariableSpaceComponent"/> and never needs a reader
/// component of its own.
/// </summary>
[ComponentEntry("GAMEPLAY", "Media Item", SortOrder = 22, Icon = "compact-disc")]
public sealed class MediaItemComponent : ComponentBase, IDynamicVariableProvider
{
    public MediaKind Kind { get; set; } = MediaKind.Floppy;
    public string MediaId { get; set; } = "";
    public string Label { get; set; } = "";
    public string Pak { get; set; } = "";
    public string World { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Series { get; set; } = "";
    public int Order { get; set; }
    public string LoreTitle { get; set; } = "";
    public string LoreBody { get; set; } = "";
    public bool Writable { get; set; }

    /// <summary>Publish this item's metadata to the shared MediaCatalog.</summary>
    public bool RegisterInCatalog { get; set; } = true;

    private bool _published;
    private IWorldElement? _owner;
    private float _scanTimer;

    public override string Name => "MediaItem";
    public override string Description => "Data carried by a floppy, cartridge or disc";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;

        if (!RegisterInCatalog)
            return;

        var root = GameRoot.Instance;
        if (root == null || root.FindOwningWorld(worldElement) == null)
            return;

        _published = PublishTo(root.Registry.Get<MediaCatalog>());
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        _published = false;
        _owner = null;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        // Authoring order often adds the component before the element joins a
        // world, so retry until the root's catalog is reachable.
        if (_published || !RegisterInCatalog)
            return;

        _scanTimer -= deltaTime;
        if (_scanTimer > 0f)
            return;

        _scanTimer = 0.5f;

        var root = GameRoot.Instance;
        if (root == null || _owner == null || root.FindOwningWorld(_owner) == null)
            return;

        _published = PublishTo(root.Registry.Get<MediaCatalog>());
    }

    /// <summary>Publish to a specific catalog, or remove this item from it.</summary>
    public bool PublishTo(MediaCatalog? catalog)
    {
        if (catalog == null || string.IsNullOrWhiteSpace(MediaId))
            return false;

        catalog.Register(ToEntry());
        return true;
    }

    public MediaEntry ToEntry() => new()
    {
        MediaId = MediaId,
        Kind = Kind,
        Label = Label,
        Pak = Pak,
        World = World,
        Icon = Icon,
        Series = Series,
        Order = Order,
        LoreTitle = LoreTitle,
        LoreBody = LoreBody,
        Writable = Writable,
    };

    public bool TryGetVariable(string name, out DynamicValue value)
    {
        switch (name.ToLowerInvariant())
        {
            case "id":
            case "mediaid":
                value = DynamicValue.FromString(MediaId);
                return true;
            case "label":
                value = DynamicValue.FromString(Label);
                return true;
            case "pak":
                value = DynamicValue.FromString(Pak);
                return true;
            case "world":
                value = DynamicValue.FromString(World);
                return true;
            case "icon":
                value = DynamicValue.FromString(Icon);
                return true;
            case "kind":
                value = DynamicValue.FromString(Kind.ToString());
                return true;
            case "series":
                value = DynamicValue.FromString(Series);
                return true;
            case "order":
                value = DynamicValue.FromInt(Order);
                return true;
            case "loretitle":
                value = DynamicValue.FromString(LoreTitle);
                return true;
            case "lorebody":
                value = DynamicValue.FromString(LoreBody);
                return true;
            case "writable":
                value = DynamicValue.FromBool(Writable);
                return true;
            default:
                value = DynamicValue.None;
                return false;
        }
    }

    /// <summary>
    /// Writable media accepts metadata edits through a dynamic variable space.
    /// The stable id, kind and writable flag stay read-only.
    /// </summary>
    public bool TrySetVariable(string name, DynamicValue value)
    {
        if (!Writable)
            return false;

        bool changed = false;

        switch (name.ToLowerInvariant())
        {
            case "label":
                if (value.TryGetString(out var label)) { Label = label; changed = true; }
                break;
            case "pak":
                if (value.TryGetString(out var pak)) { Pak = pak; changed = true; }
                break;
            case "world":
                if (value.TryGetString(out var world)) { World = world; changed = true; }
                break;
            case "icon":
                if (value.TryGetString(out var icon)) { Icon = icon; changed = true; }
                break;
            case "series":
                if (value.TryGetString(out var series)) { Series = series; changed = true; }
                break;
            case "order":
                if (value.TryGetInt(out var order)) { Order = order; changed = true; }
                break;
            case "loretitle":
                if (value.TryGetString(out var title)) { LoreTitle = title; changed = true; }
                break;
            case "lorebody":
                if (value.TryGetString(out var body)) { LoreBody = body; changed = true; }
                break;
        }

        if (!changed)
            return false;

        MarkDirty();
        PublishTo(GameRoot.Instance?.Registry.Get<MediaCatalog>());
        return true;
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Media Item");
        inspector.Enum("Kind", () => Kind, v => Kind = v);
        inspector.String("Media Id", () => MediaId, v => MediaId = v);
        inspector.String("Label", () => Label, v => Label = v);
        inspector.String("Pak", () => Pak, v => Pak = v);
        inspector.String("World", () => World, v => World = v);
        inspector.String("Icon", () => Icon, v => Icon = v);
        inspector.String("Series", () => Series, v => Series = v);
        inspector.Int("Order", () => Order, v => Order = v);
        inspector.String("Lore Title", () => LoreTitle, v => LoreTitle = v);
        inspector.String("Lore Body", () => LoreBody, v => LoreBody = v);
        inspector.Bool("Writable", () => Writable, v => Writable = v);
        inspector.Bool("Register In Catalog", () => RegisterInCatalog, v => RegisterInCatalog = v);
    }
}
