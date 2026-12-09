using System;
using V12.Basic.Launcher;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Commands;

/// <summary>
/// Inserts an item into a socket or ejects the current occupant, and restores
/// the other side on undo. The previous occupant is captured for an eject so
/// undo can put the same item back.
/// </summary>
public sealed class SocketCommand : IWorldCommand
{
    private readonly SocketComponent _socket;
    private readonly IWorldElement? _item;
    private readonly IWorldElement? _previousOccupant;
    private readonly bool _insert;

    public SocketCommand(SocketComponent socket, IWorldElement? item, bool insert)
    {
        _socket = socket ?? throw new ArgumentNullException(nameof(socket));
        _previousOccupant = socket.Occupant;
        _insert = insert;
        _item = item ?? _previousOccupant;
    }

    public string Description => _insert ? "Socket insert" : "Socket eject";

    public SocketComponent Socket => _socket;
    public IWorldElement? Item => _item;
    public IWorldElement? PreviousOccupant => _previousOccupant;
    public bool Insert => _insert;

    public void Apply(World world)
    {
        if (_insert)
        {
            if (_item != null)
                _socket.TryInsert(_item);
        }
        else
        {
            _socket.TryEject();
        }
    }

    public void Undo(World world)
    {
        if (_insert)
        {
            _socket.TryEject();
        }
        else if (_previousOccupant != null)
        {
            _socket.TryInsert(_previousOccupant);
        }
    }
}
