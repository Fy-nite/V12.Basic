using System.Numerics;
using V12.Core;

namespace V12.Basic
{
    public class BasicRegistry
    {
        public static void RegisterAll(GameRoot gameRoot)
        {
            // Registry order is update order. Gravity refreshes before the
            // physics service steps, whether AutoStep is on or PhysicsLocomotion
            // owns the step.
            V12.Gravity.Systems.GravityRegistry.RegisterAll(gameRoot);

            var physics = new V12.Physics.PhysicsService();
            gameRoot.Registry.Register("PhysicsService", physics);

            // Multiplayer is available in every host, always. The service owns
            // the supported per-session NetworkWorldLink; a game calls
            // Host()/Join() on it instead of assembling transport plumbing, and
            // RPC/button sync can ask it whether a peer exists.
            var network = new V12.Basic.Networking.NetworkService(gameRoot);
            gameRoot.Registry.Register("NetworkService", network);
            gameRoot.Registry.Register("NetworkPeerLink", network);

            // Constructed tools live here; the active one is still owned by a
            // single ToolComponent, so this is a factory, not a mode registry.
            var toolFactory = new V12.Basic.Tools.ToolFactory();
            toolFactory.Register("world-editor", () => new V12.Basic.Tools.WorldEditorTool());
            gameRoot.Registry.Register("ToolFactory", toolFactory);

            // Shared editing state: one selection and one local undo history.
            gameRoot.Registry.Register("SelectionService", new V12.Basic.Tools.SelectionService());
            gameRoot.Registry.Register("CommandHistory", new V12.Basic.Commands.CommandHistory());

            // Media items register their metadata here; the codex and terminal
            // read one shared library instead of scanning the world.
            gameRoot.Registry.Register("MediaCatalog", new V12.Basic.Launcher.MediaCatalog());

            gameRoot.Registry.Register("LocomotionSystem", new V12.Core.Systems.LocomotionSystem(gameRoot));
            gameRoot.Registry.Register("PhysicsLocomotionSystem", new V12.Core.Systems.PhysicsLocomotionSystem(gameRoot));
            gameRoot.Registry.Register("ScriptSystem", new V12.Core.Systems.ScriptSystem(gameRoot));
            gameRoot.Registry.Register("PickupSystem", new V12.Core.Systems.PickupSystem(gameRoot));
            gameRoot.Registry.Register("ButtonSystem", new V12.Core.Systems.ButtonSystem(gameRoot));
            if (gameRoot.Registry.Get(nameof(V12.UI.IUIProvider)) == null)
                gameRoot.Registry.Register(nameof(V12.UI.IUIProvider), new V12.Basic.UI.PaperUIProvider(gameRoot));
        }
    }
}
