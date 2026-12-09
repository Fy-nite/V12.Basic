using System;
using System.Collections.Generic;
using System.Linq;

namespace V12.Basic.Launcher;

/// <summary>
/// Catalog metadata for one media item. It mirrors the authoring fields on
/// <see cref="MediaItemComponent"/> without holding an element reference.
/// </summary>
public sealed class MediaEntry
{
    public string MediaId { get; set; } = "";
    public MediaKind Kind { get; set; } = MediaKind.Floppy;
    public string Label { get; set; } = "";
    public string Pak { get; set; } = "";
    public string World { get; set; } = "";
    public string Icon { get; set; } = "";
    public string Series { get; set; } = "";
    public int Order { get; set; }
    public string LoreTitle { get; set; } = "";
    public string LoreBody { get; set; } = "";
    public bool Writable { get; set; }

    public string DisplayName => string.IsNullOrWhiteSpace(Label) ? MediaId : Label;

    public string Summary => string.IsNullOrWhiteSpace(LoreTitle) ? DisplayName : LoreTitle;
}

/// <summary>
/// The launcher's media library. Media items register themselves on attach;
/// the codex and terminal read the catalog without scanning the world. Entries
/// are keyed by <see cref="MediaEntry.MediaId"/> and sorted for display.
/// </summary>
public sealed class MediaCatalog
{
    private readonly Dictionary<string, MediaEntry> _entries =
        new(StringComparer.OrdinalIgnoreCase);

    public event Action<MediaCatalog>? Changed;

    public int Count => _entries.Count;

    public IReadOnlyList<MediaEntry> All => _entries.Values
        .OrderBy(entry => entry.Series, StringComparer.OrdinalIgnoreCase)
        .ThenBy(entry => entry.Order)
        .ThenBy(entry => entry.DisplayName, StringComparer.OrdinalIgnoreCase)
        .ToList();

    public void Register(MediaEntry entry)
    {
        if (entry == null || string.IsNullOrWhiteSpace(entry.MediaId))
            return;

        _entries[entry.MediaId] = entry;
        RaiseChanged();
    }

    public bool Unregister(string mediaId)
    {
        if (string.IsNullOrWhiteSpace(mediaId) || !_entries.Remove(mediaId))
            return false;

        RaiseChanged();
        return true;
    }

    public bool TryGet(string mediaId, out MediaEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(mediaId) && _entries.TryGetValue(mediaId, out var found))
        {
            entry = found;
            return true;
        }

        entry = null!;
        return false;
    }

    public void Clear()
    {
        if (_entries.Count == 0)
            return;

        _entries.Clear();
        RaiseChanged();
    }

    private void RaiseChanged()
    {
        try { Changed?.Invoke(this); } catch { }
    }
}
