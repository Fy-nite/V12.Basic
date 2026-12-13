using System;
using System.Collections.Generic;
using System.Linq;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Networking;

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
        private bool _disposed;

        public NetworkService(GameRoot root)
        {
            _root = root ?? throw new ArgumentNullException(nameof(root));
        }

        /// <summary>True while a host or client link is running.</summary>
        public bool IsActive => _link != null;

        /// <summary>True when this process hosts the session.</summary>
        public bool IsHost => _link?.IsHost == true;

        /// <summary>True when this process joined a remote host.</summary>
        public bool IsClient => _link is { IsHost: false };

        /// <summary>Server-assigned id, or 0 while unassigned. The link fills it
        /// from the host's PlayerWelcome; every client-simulation gate keys off it.</summary>
        public long LocalPlayerId => _link?.Session.LocalPlayerId ?? 0;

        /// <summary>The linked world, or null when idle.</summary>
        public World? World => _world;

        /// <summary>The underlying link, for games that need the low-level API
        /// (voice, direct client messages, authority requests).</summary>
        public NetworkWorldLink? Link => _link;

        /// <summary>Connected players (host: clients; client: 1 for the host).</summary>
        public int PlayerCount => _link?.ConnectedPlayers.Count ?? 0;

        public IReadOnlyCollection<long> Players =>
            _link?.ConnectedPlayers ?? Array.Empty<long>();

        /// <summary>Raised on the game thread when a client joins (host only).</summary>
        public event Action<long>? ClientJoined;
        public event Action<long>? ClientLeft;

        // ── INetworkPeerLink (engine-level RPC/button bridge) ───────────────
        bool INetworkPeerLink.HasPeers
            => _link != null && (_link.IsHost ? PlayerCount > 0 : _link.IsConnected);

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

        // ── IGameService ────────────────────────────────────────────────────
        public void Initialize(GameRoot gameRoot) { }
        public void Update(GameRoot gameRoot) { }

        /// <summary>Free per-frame tick. Links are pumped by their sessions, so
        /// this only forwards events and lets a game poll without touching the
        /// link. Kept cheap on purpose.</summary>
        public void Update(float deltaTime) { }

        // ── Host / join ─────────────────────────────────────────────────────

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

                var link = string.IsNullOrWhiteSpace(bindAddress)
                    ? NetworkWorldLink.Host(session, port)
                    : NetworkWorldLink.Host(session, bindAddress!, port);

                Attach(link);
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
                    HiddenWorldPolicy.Simulate,
                    WorldSourceKind.Local);

                var link = NetworkWorldLink.Connect(session, host, resolvedPort);
                Attach(link);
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

        /// <summary>Stop hosting or leave the session, keeping the service usable
        /// for a later Host/Join.</summary>
        public void Detach()
        {
            var link = _link;
            _link = null;
            _world = null;
            if (link == null) return;

            link.ClientJoined -= OnClientJoined;
            link.ClientLeft -= OnClientLeft;
            try { link.Session.Link = null; } catch { }
            try { link.Dispose(); } catch { }
        }

        private void Attach(NetworkWorldLink link)
        {
            _link = link;
            _world = link.Session.World;
            link.ClientJoined += OnClientJoined;
            link.ClientLeft += OnClientLeft;
        }

        private void OnClientJoined(long playerId)
        {
            try { ClientJoined?.Invoke(playerId); } catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] ClientJoined handler failed"); }
        }

        private void OnClientLeft(long playerId)
        {
            try { ClientLeft?.Invoke(playerId); } catch (Exception ex) { GameRoot.Log?.Warning(ex, "[Network] ClientLeft handler failed"); }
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
}
