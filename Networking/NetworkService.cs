using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Networking;
using PlayerInfo = V12.Core.Player;

namespace V12.Basic.Networking
{
    /// <summary>
    /// Multiplayer as a first-class, always-available service.
    ///
    /// The engine has two networking stacks: the supported per-session
    /// <see cref="V12.Core.Worlds.NetworkWorldLink"/> (snapshot + deltas + value
    /// channel on the session's own cables, pumped on the game thread) and a
    /// process-wide legacy one (<c>GameRoot.SetupNetworking</c>) that only the
    /// Pulsar sample host wires up. This service standardises on the session
    /// stack so a game can just call <see cref="Host"/> / <see cref="Join"/>
    /// without assembling links or transport plumbing itself.
    ///
    /// Registered by <see cref="BasicRegistry.RegisterAll"/>, so it exists in
    /// every host and pak (component-only paks included) whether or not a
    /// session was ever started. <see cref="IsActive"/> says whether a link is
    /// live; the service itself is always present.
    /// </summary>
    public sealed class NetworkService : IGameService, INetworkPeerLink, IDisposable
    {
        private readonly GameRoot _root;
        private NetworkWorldLink? _link;
        private World? _world;
        private WorldSession? _session;
        private PlayerRegistry? _roster;
        private bool _disposed;

        public NetworkService(GameRoot root)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
        }

        /// <summary>Convenience access from any component or system.</summary>
        public static NetworkService? From(GameRoot? root)
            => root?.Registry.Get<NetworkService>();

        /// <summary>True while a host or client link is running.</summary>
        public bool IsActive => _link != null;

        /// <summary>True while the link is connected to at least one peer.</summary>
        public bool IsConnected => _link?.IsConnected == true;

        /// <summary>True when this process hosts the session.</summary>
        public bool IsHost => _link?.IsHost == true;

        /// <summary>True when this process joined a remote host.</summary>
        public bool IsClient => _link is { IsHost: false };

        /// <summary>Server-assigned id, or 0 while unassigned. The link fills it
        /// from the host's PlayerWelcome; every client-simulation gate keys off it.</summary>
        public long LocalPlayerId => _link?.Session.LocalPlayerId ?? 0;

        /// <summary>Host player id, or 0 when idle / not a host.</summary>
        public long HostPlayerId => _link?.HostPlayerId ?? 0;

        /// <summary>The linked world, or null when idle.</summary>
        public World? World => _world;

        /// <summary>The linked session, or null when idle.</summary>
        public WorldSession? Session => _session;

        /// <summary>The underlying link, for games that need the low-level API
        /// (voice, direct client messages, authority requests).</summary>
        public NetworkWorldLink? Link => _link;

        /// <summary>Name this peer announces to the roster.</summary>
        public string? LocalPlayerName { get; set; } = Environment.UserName;

        /// <summary>Connected client player ids on a host; empty on a client.</summary>
        public IReadOnlyCollection<long> Players =>
            _link?.ConnectedPlayers ?? Array.Empty<long>();

        /// <summary>Alias for <see cref="Players"/> (connected client ids).</summary>
        public IReadOnlyCollection<long> ConnectedPlayers => Players;

        /// <summary>Number of connected clients on a host (the roster count is <see cref="Roster"/>).</summary>
        public int PlayerCount => _link?.ConnectedPlayers.Count ?? 0;

        /// <summary>Every player in the session roster, including host and local player.</summary>
        public IReadOnlyCollection<PlayerInfo> Roster =>
            _session?.Players.All ?? Array.Empty<PlayerInfo>();

        /// <summary>The local player's roster entry, or null before the welcome assigns one.</summary>
        public PlayerInfo? LocalPlayer => _session?.Players.Local;

        /// <summary>The host's roster entry, or null when unknown.</summary>
        public PlayerInfo? HostPlayer => _session?.Players.Host;

        /// <summary>Raised on the game thread when a host link starts or a client link is created.</summary>
        public event Action? Started;

        /// <summary>Raised when the active link is stopped or left.</summary>
        public event Action? Stopped;

        /// <summary>Raised when the active link drops unexpectedly (poll thread; queue if mutating the world).</summary>
        public event Action? Disconnected;

        /// <summary>Raised when a client joins the host (host only; poll thread).</summary>
        public event Action<long>? ClientJoined;

        /// <summary>Raised when a client leaves the host (host only; poll thread).</summary>
        public event Action<long>? ClientLeft;

        /// <summary>Raised when any roster entry is added (host, client, or local).</summary>
        public event Action<PlayerInfo>? PlayerJoined;

        /// <summary>Raised when any roster entry is removed.</summary>
        public event Action<PlayerInfo>? PlayerLeft;

        /// <summary>Raised after the roster changes.</summary>
        public event Action? RosterChanged;

        // â”€â”€ INetworkPeerLink (engine-level RPC/button bridge) â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        bool INetworkPeerLink.HasPeers
            => (_link != null && (_link.IsHost ? PlayerCount > 0 : _link.IsConnected));

        bool INetworkPeerLink.Send(MessageDTO message)
        {
            if (_link == null || message == null) return false;
            try
            {
                // Host: the session cables broadcast to every peer (SenderToken
                // echo suppression is handled by NetworkHost). Client: to server.
                if (_link.IsHost)
                {
                    _link.Session.Cables.SendData(message);
                    return true;
                }

                return _link.SendToServer(message);
            }
            catch (Exception ex)
            {
                GameRoot.Log?.Warning(ex, "[Network] Send of {Type} failed", message.MessageType);
                return false;
            }
        }

        // â”€â”€ IGameService â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€
        public void Initialize(GameRoot gameRoot) { }
        public void Update(GameRoot gameRoot) { }
        public void Update(float deltaTime) { }

        // â”€â”€ Host / join / leave / stop â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

        /// <summary>
        /// Host <paramref name="world"/> on <paramref name="port"/>. The world's
        /// session becomes authoritative; this process keeps simulating it.
        /// </summary>
        public bool Host(World world, int port = 7777, string? bindAddress = null)
        {
            if (_disposed || world == null) return false;
            try
            {
                Detach();

                var session = _root.WorldManager.EnsureSession(
                    world,
                    WorldAuthority.Hosted,
                    HiddenWorldPolicy.Simulate,
                    WorldSourceKind.Local);
                session.Authority = WorldAuthority.Hosted;
                session.HiddenPolicy = HiddenWorldPolicy.Simulate;
                session.KeepStale = false;
                _session = session;
                _world = session.World;

                SubscribeRoster(session);
                var link = string.IsNullOrWhiteSpace(bindAddress)
                    ? NetworkWorldLink.Host(session, port, LocalPlayerName)
                    : NetworkWorldLink.Host(session, bindAddress!, port, LocalPlayerName);

                Attach(link, session);
                session.LocalPlayerId = link.HostPlayerId;
                Started?.Invoke();
                return true;
            }
            catch (Exception ex)
            {
                GameRoot.Log?.Error(ex, "[Network] Host on port {Port} failed", port);
                Detach();
                return false;
            }
        }

        /// <summary>Join a host at <paramref name="endpoint"/> ("host" or
        /// "host:port"; the port defaults to <paramref name="port"/>).</summary>
        public bool Join(World world, string endpoint, int port = 7777)
        {
            if (_disposed || world == null || string.IsNullOrWhiteSpace(endpoint)) return false;
            try
            {
                Detach();

                var (host, resolvedPort) = SplitEndpoint(endpoint, port);
                var session = _root.WorldManager.EnsureSession(
                    world,
                    WorldAuthority.Remote,
                    HiddenWorldPolicy.NetworkOnly,
                    WorldSourceKind.Local);
                session.Authority = WorldAuthority.Remote;
                session.HiddenPolicy = HiddenWorldPolicy.NetworkOnly;
                session.KeepStale = true;
                _session = session;
                _world = session.World;

                SubscribeRoster(session);
                var link = NetworkWorldLink.Connect(
                    session, host, resolvedPort, LocalPlayerName ?? Environment.UserName);
                Attach(link, session);
                Started?.Invoke();
                return true;
            }
            catch (Exception ex)
            {
                GameRoot.Log?.Error(ex, "[Network] Join '{Endpoint}' failed", endpoint);
                Detach();
                return false;
            }
        }

        /// <summary>Join using the parsed launch options (or a caller override).</summary>
        public bool ApplyOptions(World world, MultiplayerLaunchOptions options)
        {
            if (options == null) return false;
            if (options.IsClient)
                return Join(world, options.Host, options.Port);
            if (options.IsHost)
                return Host(world, options.Port, options.BindAddress);
            return false;
        }

        /// <summary>Client: leave the host. Host: stop hosting. Same as <see cref="Stop"/>.</summary>
        public void Leave() => Detach();

        /// <summary>Stop hosting or leave the session, keeping the service usable
        /// for a later Host/Join.</summary>
        public void Stop() => Detach();

        /// <summary>Stop the active link and clear its subscriptions.</summary>
        public void Detach()
        {
            bool wasActive = _link != null || _session != null;
            var link = _link;
            _link = null;
            _world = null;
            _session = null;
            UnsubscribeRoster();

            if (link != null)
            {
                link.ClientJoined -= OnClientJoined;
                link.ClientLeft -= OnClientLeft;
                link.Disconnected -= OnLinkDisconnected;
                try { link.Session.Link = null; } catch { }
                try { link.Dispose(); } catch { }
            }

            if (wasActive)
            {
                try { Stopped?.Invoke(); }
                catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] Stopped handler failed"); }
            }
        }

        private void Attach(NetworkWorldLink link, WorldSession session)
        {
            _link = link;
            _session = session;
            _world = session.World;
            link.ClientJoined += OnClientJoined;
            link.ClientLeft += OnClientLeft;
            link.Disconnected += OnLinkDisconnected;
        }

        private void SubscribeRoster(WorldSession session)
        {
            UnsubscribeRoster();
            _roster = session.Players;
            _roster.Joined += OnPlayerJoined;
            _roster.Left += OnPlayerLeft;
        }

        private void UnsubscribeRoster()
        {
            if (_roster == null) return;
            _roster.Joined -= OnPlayerJoined;
            _roster.Left -= OnPlayerLeft;
            _roster = null;
        }

        private void OnClientJoined(long playerId)
        {
            try { ClientJoined?.Invoke(playerId); }
            catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] ClientJoined handler failed"); }
        }

        private void OnClientLeft(long playerId)
        {
            try { ClientLeft?.Invoke(playerId); }
            catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] ClientLeft handler failed"); }
        }

        private void OnLinkDisconnected()
        {
            try { Disconnected?.Invoke(); }
            catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] Disconnected handler failed"); }
        }

        private void OnPlayerJoined(PlayerInfo player)
        {
            try { PlayerJoined?.Invoke(player); }
            catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] PlayerJoined handler failed"); }
            try { RosterChanged?.Invoke(); }
            catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] RosterChanged handler failed"); }
        }

        private void OnPlayerLeft(PlayerInfo player)
        {
            try { PlayerLeft?.Invoke(player); }
            catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] PlayerLeft handler failed"); }
            try { RosterChanged?.Invoke(); }
            catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] RosterChanged handler failed"); }
        }

        // â”€â”€ Link conveniences â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€â”€

        public bool SendToServer(MessageDTO message)
            => _link?.SendToServer(message) == true;

        public bool SendToClient(long playerId, MessageDTO message)
            => _link?.SendToClient(playerId, message) == true;

        public bool AssignSimulatingUser(IWorldElement element, long playerId)
            => _link?.AssignSimulatingUser(element, playerId) == true;

        public bool PublishPlayerAvatar(PlayerId playerId, Guid avatarUid)
            => _link?.PublishPlayerAvatar(playerId, avatarUid) == true;

        public bool RequestSimulatingUser(IWorldElement element)
            => _link?.RequestSimulatingUser(element) == true;

        public bool ReleaseSimulatingUser(IWorldElement element)
            => _link?.ReleaseSimulatingUser(element) == true;

        /// <summary>Client: ask the host to re-centre the shared floating-origin bubble.</summary>
        public bool RequestOriginRebase(Vector3 shift)
            => _link?.RequestOriginRebase(shift) == true;

        public bool SendVoice(ReadOnlySpan<byte> packet)
            => _link?.SendVoice(packet) == true;

        /// <summary>Host: send a message through the session cables to every peer.</summary>
        public bool Broadcast(MessageDTO message)
        {
            if (_link is not { IsHost: true } || message == null) return false;
            try
            {
                _link.Session.Cables.SendData(message);
                return true;
            }
            catch (Exception ex)
            {
                GameRoot.Log?.Warning(ex, "[Network] Broadcast of {Type} failed", message.MessageType);
                return false;
            }
        }

        /// <summary>"host:port" / "[::1]:port" / bare host. A bare host keeps the
        /// caller's port, which is what a LAN game wants.</summary>
        public static (string Host, int Port) SplitEndpoint(string endpoint, int defaultPort)
        {
            endpoint = endpoint.Trim();
            if (endpoint.StartsWith("[", StringComparison.Ordinal))
            {
                int close = endpoint.IndexOf(']');
                if (close > 0)
                {
                    string host = endpoint[1..close];
                    string rest = endpoint[(close + 1)..];
                    if (rest.StartsWith(':') && int.TryParse(rest[1..], out int v6Port))
                        return (host, v6Port);
                    return (host, defaultPort);
                }
            }

            int colon = endpoint.LastIndexOf(':');
            // A single ':' with a numeric tail is a port; more colons are IPv6.
            if (colon > 0 && endpoint.IndexOf(':') == colon
                && int.TryParse(endpoint[(colon + 1)..], out int parsed))
            {
                return (endpoint[..colon], parsed);
            }

            return (endpoint, defaultPort);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            Detach();
        }
    }

    /// <summary>Convenience accessors so components can write <c>GameRoot.Instance?.GetNetwork()</c>.</summary>
    public static class NetworkGameRootExtensions
    {
        public static NetworkService? GetNetwork(this GameRoot? root)
            => NetworkService.From(root);
    }
}
