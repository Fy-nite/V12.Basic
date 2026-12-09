using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace V12.Basic.Launcher;

/// <summary>
/// Serializable payload for one launcher save. It mirrors the fields the host
/// needs to restore the room without serializing live element references.
/// </summary>
public sealed class LauncherSaveData
{
    public string SaveId { get; set; } = "";
    public List<MediaSlotState> Slots { get; set; } = new();
    public string InsertedMediaId { get; set; } = "";
    public string EquippedToolId { get; set; } = "";
    public string CurrentWorld { get; set; } = "";
    public List<string> UnlockedMedia { get; set; } = new();
}

/// <summary>
/// JSON persistence for <see cref="LauncherStateComponent"/>. Writes through a
/// temporary file and replaces the target, so a crash cannot leave a truncated
/// save. Loads validate the payload before touching the live component.
/// </summary>
public static class LauncherPersistence
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    public static LauncherSaveData Capture(LauncherStateComponent state)
    {
        var data = new LauncherSaveData
        {
            SaveId = state.SaveId,
            InsertedMediaId = state.InsertedMediaId,
            EquippedToolId = state.EquippedToolId,
            CurrentWorld = state.CurrentWorld,
        };

        foreach (var slot in state.Slots ?? new List<MediaSlotState>())
        {
            data.Slots.Add(new MediaSlotState
            {
                SlotElementName = slot.SlotElementName,
                MediaId = slot.MediaId,
            });
        }

        data.UnlockedMedia.AddRange(state.UnlockedMedia ?? new List<string>());
        return data;
    }

    public static void Apply(LauncherStateComponent state, LauncherSaveData data)
    {
        state.SaveId = data.SaveId ?? "";
        state.InsertedMediaId = data.InsertedMediaId ?? "";
        state.EquippedToolId = data.EquippedToolId ?? "";
        state.CurrentWorld = data.CurrentWorld ?? "";

        state.Slots ??= new List<MediaSlotState>();
        state.Slots.Clear();
        foreach (var slot in data.Slots ?? new List<MediaSlotState>())
        {
            state.Slots.Add(new MediaSlotState
            {
                SlotElementName = slot.SlotElementName ?? "",
                MediaId = slot.MediaId ?? "",
            });
        }

        state.UnlockedMedia ??= new List<string>();
        state.UnlockedMedia.Clear();
        state.UnlockedMedia.AddRange(data.UnlockedMedia ?? new List<string>());
    }

    public static bool Save(LauncherStateComponent state, string path)
    {
        if (state == null || string.IsNullOrWhiteSpace(path))
            return false;

        try
        {
            string fullPath = Path.GetFullPath(path);
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            string json = JsonSerializer.Serialize(Capture(state), Options);
            string temporary = fullPath + ".tmp";
            File.WriteAllText(temporary, json);
            File.Move(temporary, fullPath, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool Load(LauncherStateComponent state, string path)
    {
        if (state == null || string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return false;

        try
        {
            string json = File.ReadAllText(path);
            var data = JsonSerializer.Deserialize<LauncherSaveData>(json, Options);
            if (data == null)
                return false;

            Apply(state, data);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
