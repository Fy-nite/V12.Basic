using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;

namespace V12.Basic.Player;

/// <summary>
/// Answers "is somebody else already the current camera?" for the player stack.
///
/// A world gets one screen view per <c>RenderViewComponent</c>, and a view with
/// no explicit camera resolves the first <see cref="CameraComponent"/> whose
/// <see cref="CameraComponent.IsCurrent"/> is true. Two current cameras make
/// that choice depend on scene order, so the player must not claim the view
/// when a scene or spectator camera already owns it.
/// </summary>
internal static class CameraOwnership
{
    /// <summary>
    /// True when an element other than <paramref name="self"/> is current.
    /// Searches the whole owning world, because an active scene camera is often
    /// a root while the player is a separate root.
    /// </summary>
    public static bool HasOtherCurrent(IWorldElement owner, IWorldElement? self)
    {
        // FindOwningWorld, not GetWorldForElement: the latter falls back to the
        // selected world, so a player built in code before it is added would
        // read an unrelated scene camera and never claim its own view.
        var world = GameRoot.Instance?.FindOwningWorld(owner);
        if (world is null)
            return HasCurrent(owner.GetRoot(), self);

        foreach (var element in world.Root)
        {
            if (HasCurrent(element, self))
                return true;
        }

        return false;
    }

    private static bool HasCurrent(IWorldElement element, IWorldElement? self)
    {
        if (!ReferenceEquals(element, self) &&
            element.GetComponent<CameraComponent>() is { IsCurrent: true })
        {
            return true;
        }

        foreach (var child in element.Children)
        {
            if (HasCurrent(child, self))
                return true;
        }

        return false;
    }
}
