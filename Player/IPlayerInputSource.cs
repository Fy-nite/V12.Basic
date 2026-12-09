using System;

namespace V12.Basic.Player;

/// <summary>
/// Produces <see cref="PlayerIntent"/>. Exactly one source is active on a rig:
/// desktop, XR, remote, replay or null. A source never moves the body.
/// </summary>
public interface IPlayerInputSource
{
    string Name { get; }

    void Sample(in PlayerContext context, ref PlayerIntent intent);
}

/// <summary>No input. Use it for servers, headless tests and cutscenes.</summary>
public sealed class NullInputSource : IPlayerInputSource
{
    public static NullInputSource Instance { get; } = new();

    public string Name => "null";

    public void Sample(in PlayerContext context, ref PlayerIntent intent) { }
}

/// <summary>
/// Intent that arrived from somewhere else: a network peer, a replay, an AI
/// driver. The rig still runs the same motion pipeline locally, so prediction,
/// motion modes and pose features behave exactly like a local player. Nothing is
/// inactive; the data source is simply remote.
/// </summary>
public sealed class RemoteInputSource : IPlayerInputSource
{
    private readonly object _gate = new();
    private PlayerIntent _intent;

    public string Name => "remote";

    /// <summary>Set the latest intent. Safe to call from the network thread.</summary>
    public void Write(in PlayerIntent intent)
    {
        lock (_gate) _intent = intent;
    }

    public void Sample(in PlayerContext context, ref PlayerIntent intent)
    {
        lock (_gate) intent = _intent;
    }
}
