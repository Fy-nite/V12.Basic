using System;
using System.Collections.Generic;
using System.Linq;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Launcher;

/// <summary>
/// The player's media library and lore unlocks. It reads the shared
/// <see cref="MediaCatalog"/> and tracks which media ids the player has seen.
/// A Paper UI binds to <see cref="Entries"/>, <see cref="Unlocked"/>,
/// <see cref="SelectedEntry"/> and <see cref="Changed"/>.
/// </summary>
[ComponentEntry("GAMEPLAY", "Codex", SortOrder = 29, Icon = "book")]
public sealed class CodexComponent : ComponentBase
{
    private List<string> _unlocked = new();

    public List<string> Unlocked
    {
        get => _unlocked ??= new List<string>();
        set => _unlocked = value ?? new List<string>();
    }

    public string SelectedMediaId { get; set; } = "";
    public bool ShowLocked { get; set; } = true;

    public override string Name => "Codex";
    public override string Description => "Media catalog and lore unlocks";

    public MediaCatalog? Catalog => _catalog;
    public IReadOnlyList<MediaEntry> Entries => _catalog?.All ?? Array.Empty<MediaEntry>();
    public int Count => _catalog?.Count ?? 0;

    public MediaEntry? SelectedEntry
    {
        get
        {
            if (_catalog == null || string.IsNullOrWhiteSpace(SelectedMediaId))
                return null;

            return _catalog.TryGet(SelectedMediaId, out var entry) ? entry : null;
        }
    }

    public event Action<CodexComponent>? Changed;

    private MediaCatalog? _catalog;
    private IWorldElement? _owner;
    private float _scanTimer;

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        _owner = worldElement;
        Resolve();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        Unsubscribe();
        _catalog = null;
        _owner = null;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_catalog != null)
            return;

        _scanTimer -= deltaTime;
        if (_scanTimer > 0f)
            return;

        _scanTimer = 0.5f;
        Resolve();
    }

    public bool IsUnlocked(string mediaId)
        => !string.IsNullOrWhiteSpace(mediaId)
           && (Unlocked ??= new List<string>())
               .Any(id => string.Equals(id, mediaId, StringComparison.OrdinalIgnoreCase));

    public bool Unlock(string mediaId)
    {
        if (string.IsNullOrWhiteSpace(mediaId) || IsUnlocked(mediaId))
            return false;

        Unlocked.Add(mediaId);
        RaiseChanged();
        return true;
    }

    public bool Unlock(MediaItemComponent media)
        => media != null && Unlock(media.MediaId);

    public bool Select(string mediaId)
    {
        mediaId ??= "";
        if (string.Equals(SelectedMediaId, mediaId, StringComparison.Ordinal))
            return false;

        SelectedMediaId = mediaId;
        RaiseChanged();
        return true;
    }

    public void ImportUnlocked(IEnumerable<string> mediaIds)
    {
        Unlocked ??= new List<string>();
        Unlocked.Clear();

        foreach (string id in mediaIds ?? Enumerable.Empty<string>())
        {
            if (!string.IsNullOrWhiteSpace(id) && !IsUnlocked(id))
                Unlocked.Add(id);
        }

        RaiseChanged();
    }

    public IReadOnlyList<string> ExportUnlocked() => (Unlocked ??= new List<string>()).ToList();

    public void Refresh()
    {
        Resolve();
        RaiseChanged();
    }

    /// <summary>
    /// Bind directly to a catalog. The host or a test can call this; otherwise
    /// the component resolves the registry's shared catalog on attach.
    /// </summary>
    public void Bind(MediaCatalog? catalog)
    {
        if (ReferenceEquals(catalog, _catalog))
            return;

        Unsubscribe();
        _catalog = catalog;

        if (_catalog != null)
            _catalog.Changed += HandleCatalogChanged;

        RaiseChanged();
    }

    private void Resolve()
    {
        var root = GameRoot.Instance;
        if (root == null)
            return;

        // Only bind the catalog of the root this element actually lives in;
        // another GameRoot may be current while this world is still loading.
        if (_owner != null && root.FindOwningWorld(_owner) == null)
            return;

        Bind(root.Registry.Get<MediaCatalog>());
    }

    private void Unsubscribe()
    {
        if (_catalog != null)
            _catalog.Changed -= HandleCatalogChanged;
    }

    private void HandleCatalogChanged(MediaCatalog catalog) => RaiseChanged();

    private void RaiseChanged()
    {
        try { Changed?.Invoke(this); } catch { }
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Codex");
        inspector.Bool("Show Locked", () => ShowLocked, v => ShowLocked = v);
        inspector.String("Selected Media", () => SelectedMediaId, v => Select(v));
        inspector.ReadOnly("Entries", Count);
        inspector.ReadOnly("Unlocked", Unlocked.Count);
        inspector.ReadOnly("Selected Title", SelectedEntry?.Summary ?? "(none)");
        inspector.Button("Unlock All", () =>
        {
            foreach (var entry in Entries)
                Unlock(entry.MediaId);
        });
        inspector.Button("Clear Unlocks", () =>
        {
            Unlocked.Clear();
            RaiseChanged();
        });
        inspector.Button("Refresh", Refresh);
    }
}
