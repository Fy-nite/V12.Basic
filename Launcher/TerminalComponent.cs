using System;
using System.Collections.Generic;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Launcher;

/// <summary>
/// Binds a launcher screen to a <see cref="ComputerComponent"/>. It exposes the
/// computer state, inserted media, pak/world and Boot/Eject actions as data for
/// a Paper UI, and raises <see cref="Changed"/> when any of it moves.
/// </summary>
[ComponentEntry("GAMEPLAY", "Terminal", SortOrder = 26, Icon = "desktop")]
public sealed class TerminalComponent : ComponentBase
{
    public string Title { get; set; } = "Scramble";
    public bool ShowLore { get; set; } = true;

    public override string Name => "Terminal";
    public override string Description => "Binds a launcher screen to a ComputerComponent";

    public ComputerComponent? Computer => _computer;
    public ComputerBootState State => _computer?.State ?? ComputerBootState.Off;
    public string Pak => _computer?.BootPak ?? "";
    public string World => _computer?.BootWorld ?? "";
    public IWorldElement? Media => _computer?.InsertedMedia;

    public string MediaLabel { get; private set; } = "";
    public string MediaId { get; private set; } = "";
    public string LoreTitle { get; private set; } = "";
    public string LoreBody { get; private set; } = "";
    public string Series { get; private set; } = "";
    public int Order { get; private set; }

    public event Action<TerminalComponent>? Changed;

    private ComputerComponent? _computer;
    private float _scanTimer;

    public string StatusText => State switch
    {
        ComputerBootState.Running => string.IsNullOrWhiteSpace(World)
            ? $"Running {Pak}"
            : $"Running {Pak} / {World}",
        ComputerBootState.Ready => string.IsNullOrWhiteSpace(MediaLabel)
            ? "Media ready"
            : $"Ready: {MediaLabel}",
        _ => "No media",
    };

    public string ActionLabel => State == ComputerBootState.Running ? "Eject" : "Boot";

    public IReadOnlyList<string> Lines
    {
        get
        {
            var lines = new List<string> { Title, StatusText };
            if (!string.IsNullOrWhiteSpace(MediaLabel)) lines.Add(MediaLabel);
            if (!string.IsNullOrWhiteSpace(Pak)) lines.Add($"Pak: {Pak}");
            if (!string.IsNullOrWhiteSpace(World)) lines.Add($"World: {World}");
            if (ShowLore && !string.IsNullOrWhiteSpace(LoreTitle)) lines.Add(LoreTitle);
            return lines;
        }
    }

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        Resolve();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        Unsubscribe();
        _computer = null;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        if (_computer != null)
            return;

        _scanTimer -= deltaTime;
        if (_scanTimer > 0f)
            return;

        _scanTimer = 0.5f;
        Resolve();
    }

    public void Boot() => _computer?.Boot();

    public bool Eject() => _computer?.Eject() == true;

    public void Refresh()
    {
        Resolve();
        ReadMedia();
        try { Changed?.Invoke(this); } catch { }
    }

    private void Resolve()
    {
        if (Owner == null)
            return;

        var computer = Owner.GetComponent<ComputerComponent>()
            ?? FindChildWithComponent<ComputerComponent>(Owner)
            ?? FindAncestorWithComponent<ComputerComponent>(Owner);

        if (ReferenceEquals(computer, _computer))
        {
            ReadMedia();
            return;
        }

        Unsubscribe();
        _computer = computer;

        if (_computer != null)
        {
            _computer.MediaChanged += HandleMediaChanged;
            _computer.StateChanged += HandleStateChanged;
            _computer.BootRequested += HandleBootRequested;
        }

        ReadMedia();
        try { Changed?.Invoke(this); } catch { }
    }

    private void Unsubscribe()
    {
        if (_computer == null)
            return;

        _computer.MediaChanged -= HandleMediaChanged;
        _computer.StateChanged -= HandleStateChanged;
        _computer.BootRequested -= HandleBootRequested;
    }

    private void HandleMediaChanged(ComputerComponent computer, IWorldElement? media)
    {
        ReadMedia();
        try { Changed?.Invoke(this); } catch { }
    }

    private void HandleStateChanged(ComputerComponent computer, ComputerBootState state)
    {
        try { Changed?.Invoke(this); } catch { }
    }

    private void HandleBootRequested(ComputerComponent computer, string pak, string world)
    {
        try { Changed?.Invoke(this); } catch { }
    }

    private void ReadMedia()
    {
        var item = _computer?.InsertedMedia?.GetComponent<MediaItemComponent>();
        MediaLabel = item?.Label ?? "";
        MediaId = item?.MediaId ?? "";
        LoreTitle = item?.LoreTitle ?? "";
        LoreBody = item?.LoreBody ?? "";
        Series = item?.Series ?? "";
        Order = item?.Order ?? 0;
    }

    private static T? FindChildWithComponent<T>(IWorldElement owner) where T : class, IComponent
    {
        foreach (var child in Descendants(owner))
            if (child.GetComponent<T>() is { } component)
                return component;

        return null;
    }

    private static T? FindAncestorWithComponent<T>(IWorldElement owner) where T : class, IComponent
    {
        for (var current = owner.Parent; current != null; current = current.Parent)
            if (current.GetComponent<T>() is { } component)
                return component;

        return null;
    }

    private static IEnumerable<IWorldElement> Descendants(IWorldElement root)
    {
        foreach (var child in root.Children)
        {
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Terminal");
        inspector.String("Title", () => Title, v => Title = v);
        inspector.Bool("Show Lore", () => ShowLore, v => ShowLore = v);
        inspector.ReadOnly("State", State);
        inspector.ReadOnly("Media", MediaLabel);
        inspector.ReadOnly("Pak", Pak);
        inspector.ReadOnly("World", World);
        inspector.ReadOnly("Status", StatusText);
        inspector.Button("Boot", Boot);
        inspector.Button("Eject", () => { Eject(); });
        inspector.Button("Refresh", Refresh);
    }
}
