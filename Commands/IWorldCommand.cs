using V12.Core;

namespace V12.Basic.Commands;

/// <summary>
/// One reversible world edit. Apply and Undo must be symmetric; a command keeps
/// enough state to restore exactly what it changed.
/// </summary>
public interface IWorldCommand
{
    string Description { get; }

    void Apply(World world);

    void Undo(World world);
}
