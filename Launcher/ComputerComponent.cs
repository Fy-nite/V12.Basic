using System;
using System.Collections.Generic;
using V12.Basic.Variables;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Launcher;

public enum ComputerBootState
{
    Off,
    Ready,
    Running,
}

/// <summary>
/// The bridge between a socket and a dynamic variable space. It listens to a
/// <see cref="SocketComponent"/>, reads <c>media/pak</c> and <c>media/world</c>
/// from the space when media is inserted, and raises <see cref="BootRequested"/>
/// for the game/host to perform the actual world switch. It never loads a pak
/// itself, which keeps the engine boundary clean.
/// </summary>
[ComponentEntry("GAMEPLAY", "Computer", SortOrder = 25, Icon = "desktop")]
public sealed class ComputerComponent : ComponentBase
{
    public bool Power { get; set; } = true;
    public bool AutoBoot { get; set; } = true;

    public ComputerBootState State { get; private set; } = ComputerBootState.Off;
    public IWorldElement? InsertedMedia { get; private set; }
    public SocketComponent? Socket => _socket;
    public DynamicVariableSpaceComponent? Space => _space;
    public string BootPak { get; private set; } = "";
    public string BootWorld { get; private set; } = "";

    public event Action<ComputerComponent, string, string>? BootRequested;
    public event Action<ComputerComponent, IWorldElement?>? MediaChanged;
    public event Action<ComputerComponent, ComputerBootState>? StateChanged;

    private SocketComponent? _socket;
    private DynamicVariableSpaceComponent? _space;
    private float _resolveTimer;

    public override string Name => "Computer";
    public override string Description => "Reads inserted media and requests a boot";

    public override void OnAttach(IWorldElement worldElement)
    {
        base.OnAttach(worldElement);
        Resolve();
    }

    public override void OnDetach(IWorldElement worldElement)
    {
        Unsubscribe();
        _socket = null;
        _space = null;
        base.OnDetach(worldElement);
    }

    public override void Update(float deltaTime)
    {
        _resolveTimer -= deltaTime;
        if ((_socket == null || _space == null) && _resolveTimer <= 0f)
        {
            _resolveTimer = 0.5f;
            Resolve();
        }

        // The socket can insert before this component has subscribed (authoring
        // order, or a load that resolves components late). Sync the occupant so
        // the drive never sits Ready with an empty BootPak.
        if (_socket?.Occupant is { } occupant && !ReferenceEquals(InsertedMedia, occupant))
            HandleInsert(_socket, occupant);
    }

    public void Boot()
    {
        if (!Power || State == ComputerBootState.Running || string.IsNullOrWhiteSpace(BootPak))
            return;

        SetState(ComputerBootState.Running);
        try { BootRequested?.Invoke(this, BootPak, BootWorld); } catch { }
    }

    public bool Eject() => _socket?.TryEject() == true;

    /// <summary>Re-read the space, for a value change that did not reinsert.</summary>
    public void RefreshMedia() => ReadMedia();

    private void Resolve()
    {
        if (Owner == null)
            return;

        var socket = Owner.GetComponent<SocketComponent>()
            ?? FindChildWithComponent<SocketComponent>(Owner);
        var space = Owner.GetComponent<DynamicVariableSpaceComponent>()
            ?? FindChildWithComponent<DynamicVariableSpaceComponent>(Owner);

        if (!ReferenceEquals(socket, _socket))
        {
            Unsubscribe();
            _socket = socket;
            if (_socket != null)
            {
                _socket.OnInsert += HandleInsert;
                _socket.OnRemove += HandleRemove;
                if (_socket.Occupant != null)
                    ReadMedia();
            }
        }

        _space = space;
        if (_socket?.Occupant != null && _space != null)
            ReadMedia();

        SetState(Power ? (_socket?.Occupant != null ? ComputerBootState.Ready : ComputerBootState.Off) : ComputerBootState.Off);
    }

    private void Unsubscribe()
    {
        if (_socket == null)
            return;

        _socket.OnInsert -= HandleInsert;
        _socket.OnRemove -= HandleRemove;
    }

    private void HandleInsert(SocketComponent socket, IWorldElement item)
    {
        InsertedMedia = item;
        ReadMedia();
        SetState(Power ? ComputerBootState.Ready : ComputerBootState.Off);
        try { MediaChanged?.Invoke(this, item); } catch { }

        if (AutoBoot)
            Boot();
    }

    private void HandleRemove(SocketComponent socket, IWorldElement item)
    {
        InsertedMedia = null;
        BootPak = "";
        BootWorld = "";
        SetState(ComputerBootState.Off);
        try { MediaChanged?.Invoke(this, null); } catch { }
    }

    private void ReadMedia()
    {
        BootPak = "";
        BootWorld = "";

        var media = _socket?.Occupant?.GetComponent<MediaItemComponent>();
        if (media != null)
        {
            BootPak = media.Pak;
            BootWorld = media.World;
            return;
        }

        if (_space == null)
            return;

        if (_space.TryGetString("pak", out string pak))
            BootPak = pak;
        if (_space.TryGetString("world", out string world))
            BootWorld = world;
    }

    private void SetState(ComputerBootState state)
    {
        if (State == state)
            return;

        State = state;
        try { StateChanged?.Invoke(this, state); } catch { }
    }

    private static T? FindChildWithComponent<T>(IWorldElement owner) where T : class, IComponent
    {
        foreach (var child in Descendants(owner))
            if (child.GetComponent<T>() is { } component)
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
        inspector.Section("Computer");
        inspector.Bool("Power", () => Power, v => Power = v);
        inspector.Bool("Auto Boot", () => AutoBoot, v => AutoBoot = v);
        inspector.ReadOnly("State", State);
        inspector.ReadOnly("Media", InsertedMedia?.Name ?? "(empty)");
        inspector.ReadOnly("Pak", BootPak);
        inspector.ReadOnly("World", BootWorld);
        inspector.Button("Boot", Boot);
        inspector.Button("Eject", () => Eject());
        inspector.Button("Refresh Media", RefreshMedia);
    }
}
