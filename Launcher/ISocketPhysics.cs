namespace V12.Basic.Launcher;

/// <summary>
/// Optional socket physics contract. A component that drives an element's
/// motion implements this to suspend itself while the element is socketed and
/// resume when it is ejected. Sockets never need to know the concrete physics
/// component type.
/// </summary>
public interface ISocketPhysics
{
    void OnSocketInserted(SocketComponent socket);
    void OnSocketEjected(SocketComponent socket);
}
