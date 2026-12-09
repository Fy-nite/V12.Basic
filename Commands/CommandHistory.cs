using System;
using System.Collections.Generic;
using V12.Core;

namespace V12.Basic.Commands;

/// <summary>
/// Local undo/redo history. The editor pushes one command per completed action;
/// a drag previews directly and commits a single command on release.
/// </summary>
public sealed class CommandHistory
{
    private readonly List<IWorldCommand> _undo = new();
    private readonly List<IWorldCommand> _redo = new();

    public int Limit { get; set; } = 200;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoCount => _undo.Count;
    public int RedoCount => _redo.Count;

    public event Action? Changed;

    public bool Execute(IWorldCommand command, World? world)
    {
        if (command == null || world == null)
            return false;

        command.Apply(world);
        _undo.Add(command);
        _redo.Clear();
        Trim();
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Undo the last command and hand it back so a caller can publish the
    /// resulting state to other peers.
    /// </summary>
    public bool TryUndo(World? world, out IWorldCommand? command)
    {
        command = null;

        if (world == null || _undo.Count == 0)
            return false;

        command = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        command.Undo(world);
        _redo.Add(command);
        Changed?.Invoke();
        return true;
    }

    /// <summary>
    /// Redo the last undone command and hand it back so a caller can publish
    /// the resulting state to other peers.
    /// </summary>
    public bool TryRedo(World? world, out IWorldCommand? command)
    {
        command = null;

        if (world == null || _redo.Count == 0)
            return false;

        command = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        command.Apply(world);
        _undo.Add(command);
        Changed?.Invoke();
        return true;
    }

    public bool Undo(World? world) => TryUndo(world, out _);

    public bool Redo(World? world) => TryRedo(world, out _);

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }

    private void Trim()
    {
        while (_undo.Count > Math.Max(1, Limit))
            _undo.RemoveAt(0);
    }
}
