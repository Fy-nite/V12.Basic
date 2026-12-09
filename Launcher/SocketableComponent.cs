using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.UI;

namespace V12.Basic.Launcher;

/// <summary>
/// Marks an element as something a <see cref="SocketComponent"/> may hold. The
/// item keeps its own transform and physics; the socket stores and restores
/// them on eject.
/// </summary>
[ComponentEntry("GAMEPLAY", "Socketable", SortOrder = 23, Icon = "plug")]
public sealed class SocketableComponent : ComponentBase
{
    public string SocketType { get; set; } = "Default";
    public bool CanSocket { get; set; } = true;

    /// <summary>Optional comma-separated tags the socket must match.</summary>
    public string FilterTags { get; set; } = "";

    private SocketComponent? _socket;

    /// <summary>The socket currently holding this item, if any. Runtime-only.</summary>
    public SocketComponent? Socket => _socket;

    internal void SetSocket(SocketComponent? socket) => _socket = socket;

    public override string Name => "Socketable";
    public override string Description => "Can be held by a matching socket";

    public override IWorldElement BuildUI() => new Element();

    public override void BuildInspector(IInspector inspector)
    {
        inspector.Section("Socketable");
        inspector.String("Socket Type", () => SocketType, v => SocketType = v);
        inspector.Bool("Can Socket", () => CanSocket, v => CanSocket = v);
        inspector.String("Filter Tags", () => FilterTags, v => FilterTags = v);
    }
}
