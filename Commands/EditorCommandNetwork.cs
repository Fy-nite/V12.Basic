using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.Json;
using V12.Basic.Launcher;
using V12.Components;
using V12.Core;
using V12.Core.Core.Interfaces;
using V12.Core.Interfaces.Renderer;
using V12.Core.Networking;

namespace V12.Basic.Commands;

/// <summary>The editor actions that can cross the wire.</summary>
public enum EditorCommandKind
{
    Transform = 1,
    Delete = 2,
    Spawn = 3,
    Reparent = 4,
    Property = 5,
    Material = 6,
    Socket = 7,
    Duplicate = 8,
}

/// <summary>
/// One editor edit as data. Positions are stored as separate vectors rather
/// than a <see cref="TRS"/> so the BSON payload stays a plain DTO. Spawns carry
/// the engine's <see cref="ElementSyncDTO"/> so components and children use the
/// same serialization as snapshots.
/// </summary>
public sealed class EditorCommandDTO
{
    public EditorCommandKind Kind { get; set; }
    public Guid WorldId { get; set; }
    public Guid ElementUid { get; set; }
    public long ElementId { get; set; }
    public Guid ParentUid { get; set; }
    public long ParentId { get; set; }
    public Guid ActorUid { get; set; }
    public bool PreserveIds { get; set; }
    public long ComponentId { get; set; }
    public string ComponentType { get; set; } = "";
    public string PropertyName { get; set; } = "";
    public string ValueType { get; set; } = "";
    public string ValueJson { get; set; } = "";
    public MaterialState? Material { get; set; }
    public Guid ItemUid { get; set; }
    public long ItemId { get; set; }
    public bool SocketInsert { get; set; }
    public Vector3 Position { get; set; }
    public Quaternion Rotation { get; set; } = Quaternion.Identity;
    public Vector3 Scale { get; set; } = Vector3.One;
    public ElementSyncDTO? Element { get; set; }
}

/// <summary>
/// The small part of a world link the editor relay needs. A real session uses
/// <see cref="NetworkWorldLinkEditorTransport"/>; tests can drive the same
/// contract without opening a socket.
/// </summary>
public interface IEditorCommandTransport
{
    bool IsHost { get; }
    bool SendToServer(MessageDTO message);
    bool SendToAll(MessageDTO message);

    event Action<long, MessageDTO>? CommandReceived;
    event Action<MessageDTO>? ServerMessage;
}

/// <summary>Adapts a <see cref="NetworkWorldLink"/> to the editor transport contract.</summary>
public sealed class NetworkWorldLinkEditorTransport : IEditorCommandTransport, IDisposable
{
    private readonly WorldSession _session;
    private readonly NetworkWorldLink _link;
    private bool _disposed;

    public NetworkWorldLinkEditorTransport(WorldSession session, NetworkWorldLink link)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _link = link ?? throw new ArgumentNullException(nameof(link));
        _link.CommandReceived += ForwardCommand;
        _link.ServerMessage += ForwardServerMessage;
    }

    public bool IsHost => _link.IsHost;

    public bool SendToServer(MessageDTO message)
        => !_disposed && _link.SendToServer(message);

    public bool SendToAll(MessageDTO message)
    {
        if (_disposed || message == null)
            return false;

        _session.Cables.SendData(message);
        return true;
    }

    public event Action<long, MessageDTO>? CommandReceived;
    public event Action<MessageDTO>? ServerMessage;

    private void ForwardCommand(long playerId, MessageDTO message)
        => CommandReceived?.Invoke(playerId, message);

    private void ForwardServerMessage(MessageDTO message)
        => ServerMessage?.Invoke(message);

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _link.CommandReceived -= ForwardCommand;
        _link.ServerMessage -= ForwardServerMessage;
    }
}

/// <summary>
/// Replicates <see cref="WorldEditorTool"/> edits through the session link.
/// <para>
/// A client sends a command to the host; the host validates that the sender
/// simulates the element, applies it, and forwards it to the other peers. A
/// host broadcasts directly. Remote commands are applied straight to the
/// world, never through the local <see cref="CommandHistory"/>, so undo stays
/// local to the peer that made the edit.
/// </para>
/// </summary>
public sealed class EditorCommandNetwork : IDisposable
{
    private static readonly byte[] Magic = { (byte)'V', (byte)'1', (byte)'2', (byte)'E' };

    private static readonly JsonSerializerOptions ValueJson = new()
    {
        IncludeFields = true,
    };

    private readonly WorldSession _session;
    private readonly IEditorCommandTransport _transport;
    private readonly bool _ownsTransport;
    private readonly Dictionary<Guid, long> _authored = new();
    private bool _disposed;

    /// <summary>Commands applied from another peer. Useful for tests and diagnostics.</summary>
    public int AppliedCommands { get; private set; }

    public WorldSession Session => _session;
    public bool IsHost => _transport.IsHost;
    public bool IsDisposed => _disposed;

    /// <summary>
    /// Attach to a session whose link is a live <see cref="NetworkWorldLink"/>.
    /// Returns null for a local-only session, so the editor keeps working solo.
    /// </summary>
    public static EditorCommandNetwork? Attach(WorldSession? session)
    {
        if (session?.Link is not NetworkWorldLink link)
            return null;

        return new EditorCommandNetwork(
            session,
            new NetworkWorldLinkEditorTransport(session, link),
            ownsTransport: true);
    }

    public EditorCommandNetwork(
        WorldSession session,
        IEditorCommandTransport transport,
        bool ownsTransport = false)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _ownsTransport = ownsTransport;

        _transport.CommandReceived += OnCommandReceived;
        _transport.ServerMessage += OnServerMessage;
    }

    /// <summary>Publish a local transform edit. The caller already applied it.</summary>
    public bool SendTransform(IWorldElement element, TRS before, TRS after)
    {
        if (element == null)
            return false;

        return Send(new EditorCommandDTO
        {
            Kind = EditorCommandKind.Transform,
            WorldId = _session.World.Id,
            ElementUid = element.Uid,
            ElementId = element.Id,
            Position = after.Position,
            Rotation = after.Rotation,
            Scale = after.Scale,
        });
    }

    /// <summary>Publish a local delete. The caller already removed the element.</summary>
    public bool SendDelete(IWorldElement element)
    {
        if (element == null)
            return false;

        return Send(new EditorCommandDTO
        {
            Kind = EditorCommandKind.Delete,
            WorldId = _session.World.Id,
            ElementUid = element.Uid,
            ElementId = element.Id,
        });
    }

    /// <summary>
    /// Publish a spawn. A host has already added the element locally and this
    /// broadcasts it; a client sends the authored payload and waits for the
    /// host's id-assigned copy.
    /// </summary>
    public bool SendSpawn(
        IWorldElement element,
        IWorldElement? parent = null,
        IWorldElement? actor = null,
        bool preserveIds = false)
    {
        if (element == null)
            return false;

        var payload = AncientCompressor.CompressElement(element);
        if (payload == null)
            return false;

        var actualParent = parent ?? element.Parent;

        return Send(new EditorCommandDTO
        {
            Kind = EditorCommandKind.Spawn,
            WorldId = _session.World.Id,
            ElementUid = element.Uid,
            ElementId = element.Id,
            ParentUid = actualParent?.Uid ?? Guid.Empty,
            ParentId = actualParent?.Id ?? 0L,
            ActorUid = actor?.Uid ?? Guid.Empty,
            PreserveIds = preserveIds,
            Element = payload,
        });
    }

    /// <summary>
    /// Publish a local reparent. The caller has already moved the element and
    /// applied the new local pose.
    /// </summary>
    public bool SendReparent(IWorldElement element, IWorldElement? newParent)
    {
        if (element == null)
            return false;

        var local = element.LocalTransform;

        return Send(new EditorCommandDTO
        {
            Kind = EditorCommandKind.Reparent,
            WorldId = _session.World.Id,
            ElementUid = element.Uid,
            ElementId = element.Id,
            ParentUid = newParent?.Uid ?? Guid.Empty,
            ParentId = newParent?.Id ?? 0L,
            Position = local.Position,
            Rotation = local.Rotation,
            Scale = local.Scale,
        });
    }

    /// <summary>
    /// Publish a local property edit. The caller has already applied it. The
    /// value is serialized with its declared property type so the receiver can
    /// rebuild the exact type (including Vector3/Quaternion fields).
    /// </summary>
    public bool SendProperty(
        IWorldElement element,
        IComponent component,
        string propertyName,
        Type valueType,
        object? value)
    {
        if (element == null || component == null || valueType == null
            || string.IsNullOrWhiteSpace(propertyName))
            return false;

        string json;
        try
        {
            json = value == null
                ? ""
                : JsonSerializer.Serialize(value, valueType, ValueJson);
        }
        catch
        {
            return false;
        }

        return Send(new EditorCommandDTO
        {
            Kind = EditorCommandKind.Property,
            WorldId = _session.World.Id,
            ElementUid = element.Uid,
            ElementId = element.Id,
            ComponentId = component.Id,
            ComponentType = component.GetType().Name,
            PropertyName = propertyName,
            ValueType = $"{valueType.FullName}, {valueType.Assembly.GetName().Name}",
            ValueJson = json,
        });
    }

    /// <summary>
    /// Publish a material snapshot. The caller has already applied it.
    /// </summary>
    public bool SendMaterial(
        IWorldElement element,
        MaterialComponent material,
        MaterialState state)
    {
        if (element == null || material == null || state == null)
            return false;

        return Send(new EditorCommandDTO
        {
            Kind = EditorCommandKind.Material,
            WorldId = _session.World.Id,
            ElementUid = element.Uid,
            ElementId = element.Id,
            ComponentId = material.Id,
            ComponentType = material.GetType().Name,
            Material = state.Copy(),
        });
    }

    /// <summary>
    /// Publish a socket insert or eject. The socket owner element is the target;
    /// the item identifies what was inserted or ejected.
    /// </summary>
    public bool SendSocket(
        IWorldElement socketOwner,
        SocketComponent socket,
        IWorldElement? item,
        bool insert)
    {
        if (socketOwner == null || socket == null)
            return false;

        return Send(new EditorCommandDTO
        {
            Kind = EditorCommandKind.Socket,
            WorldId = _session.World.Id,
            ElementUid = socketOwner.Uid,
            ElementId = socketOwner.Id,
            ComponentId = socket.Id,
            ComponentType = socket.GetType().Name,
            ItemUid = item?.Uid ?? Guid.Empty,
            ItemId = item?.Id ?? 0L,
            SocketInsert = insert,
        });
    }

    /// <summary>
    /// Publish a duplicated subtree. The caller has already added its local
    /// copy; the receiver adds the same id-preserved subtree once.
    /// </summary>
    public bool SendDuplicate(
        IWorldElement duplicate,
        IWorldElement? parent = null,
        IWorldElement? actor = null)
    {
        if (duplicate == null)
            return false;

        var payload = AncientCompressor.CompressElement(duplicate);
        if (payload == null)
            return false;

        var actualParent = parent ?? duplicate.Parent;

        return Send(new EditorCommandDTO
        {
            Kind = EditorCommandKind.Duplicate,
            WorldId = _session.World.Id,
            ElementUid = duplicate.Uid,
            ElementId = duplicate.Id,
            ParentUid = actualParent?.Uid ?? Guid.Empty,
            ParentId = actualParent?.Id ?? 0L,
            ActorUid = actor?.Uid ?? Guid.Empty,
            PreserveIds = true,
            Element = payload,
        });
    }

    private bool Send(EditorCommandDTO dto)
    {
        if (_disposed)
            return false;

        var message = new MessageDTO
        {
            Sender = new Uri(_transport.IsHost
                ? "networkcables://worldhost"
                : "networkcables://client"),
            MessageType = MessageType.Command,
            Message = Encode(dto),
        };

        return _transport.IsHost
            ? _transport.SendToAll(message)
            : _transport.SendToServer(message);
    }

    /// <summary>Host: a client-authored edit arrived.</summary>
    private void OnCommandReceived(long playerId, MessageDTO message)
    {
        if (_disposed || !TryDecode(message.Message, out var dto))
            return;

        if (!TryApply(dto, playerId, requireAuthority: true, out var applied))
            return;

        AppliedCommands++;

        // A spawn gets a host-assigned id, so the host re-serializes the
        // element it actually created and sends that to every client,
        // including the author. Other commands forward the original bytes and
        // skip the author via SenderToken.
        if ((dto.Kind == EditorCommandKind.Spawn
             || dto.Kind == EditorCommandKind.Duplicate)
            && applied != null)
        {
            _transport.SendToAll(CreateSubtreeBroadcast(applied, dto.Kind));
            return;
        }

        var outgoing = new MessageDTO
        {
            Sender = new Uri("networkcables://worldhost"),
            MessageType = MessageType.Command,
            Message = message.Message,
            SenderToken = message.SenderToken,
        };

        _transport.SendToAll(outgoing);
    }

    /// <summary>Client: the host forwarded an edit.</summary>
    private void OnServerMessage(MessageDTO message)
    {
        if (_disposed || !TryDecode(message.Message, out var dto))
            return;

        if (TryApply(dto, 0L, requireAuthority: false, out _))
            AppliedCommands++;
    }

    private bool TryApply(
        EditorCommandDTO dto,
        long playerId,
        bool requireAuthority,
        out IWorldElement? applied)
    {
        applied = null;

        if (dto.WorldId != Guid.Empty
            && _session.World.Id != Guid.Empty
            && dto.WorldId != _session.World.Id)
            return false;

        if (dto.Kind == EditorCommandKind.Spawn)
            return TryApplySpawn(dto, playerId, requireAuthority, out applied);

        if (dto.Kind == EditorCommandKind.Duplicate)
            return TryApplySpawn(dto, playerId, requireAuthority, out applied);

        var element = FindElement(dto);
        if (element == null)
            return false;

        if (requireAuthority
            && !CanPlayerWrite(element, playerId))
            return false;

        if (dto.Kind == EditorCommandKind.Property)
            return TryApplyProperty(element, dto, out applied);

        if (dto.Kind == EditorCommandKind.Material)
            return TryApplyMaterial(element, dto, out applied);

        if (dto.Kind == EditorCommandKind.Socket)
            return TryApplySocket(element, dto, playerId, requireAuthority, out applied);

        switch (dto.Kind)
        {
            case EditorCommandKind.Transform:
                element.LocalTransform = new TRS(dto.Position, dto.Rotation, dto.Scale);
                applied = element;
                return true;

            case EditorCommandKind.Delete:
                if (element.Parent != null)
                    element.Parent.RemoveChild(element);
                else
                    _session.World.RemoveElement(element);
                if (element.Uid != Guid.Empty)
                    _authored.Remove(element.Uid);
                applied = element;
                return true;

            case EditorCommandKind.Reparent:
            {
                if (!TryFindParent(dto, out var newParent))
                    return false;

                if (newParent != null && IsDescendantOf(newParent, element))
                    return false;

                if (newParent != null)
                {
                    newParent.AddChild(element);
                }
                else
                {
                    if (element.Parent != null)
                        element.Parent.RemoveChild(element);
                    else
                        _session.World.RemoveElement(element);

                    _session.World.AddElement(element);
                }

                element.LocalTransform = new TRS(dto.Position, dto.Rotation, dto.Scale);
                applied = element;
                return true;
            }

            default:
                return false;
        }
    }

    private bool TryApplyProperty(
        IWorldElement element,
        EditorCommandDTO dto,
        out IWorldElement? applied)
    {
        applied = null;

        var component = FindComponent(element, dto);
        if (component == null)
            return false;

        var valueType = ResolveType(dto.ValueType);
        if (valueType == null)
            return false;

        object? value = null;
        if (!string.IsNullOrEmpty(dto.ValueJson))
        {
            try
            {
                value = JsonSerializer.Deserialize(dto.ValueJson, valueType, ValueJson);
            }
            catch
            {
                return false;
            }
        }

        var command = PropertyCommand.TryCreate(
            element, component, dto.PropertyName, value);
        if (command == null)
            return false;

        command.Apply(_session.World);
        applied = element;
        return true;
    }

    private bool TryApplyMaterial(
        IWorldElement element,
        EditorCommandDTO dto,
        out IWorldElement? applied)
    {
        applied = null;

        if (dto.Material == null)
            return false;

        var material = FindComponent(element, dto) as MaterialComponent;
        if (material == null)
            return false;

        dto.Material.Apply(material);
        applied = element;
        return true;
    }

    private bool TryApplySocket(
        IWorldElement element,
        EditorCommandDTO dto,
        long playerId,
        bool requireAuthority,
        out IWorldElement? applied)
    {
        applied = null;

        var socket = FindComponent(element, dto) as SocketComponent;
        if (socket == null)
            return false;

        var item = FindItem(dto);

        if (requireAuthority
            && item != null
            && !CanPlayerWrite(item, playerId))
            return false;

        if (dto.SocketInsert)
        {
            if (item == null || !socket.TryInsert(item))
                return false;
        }
        else
        {
            if (item != null && !ReferenceEquals(socket.Occupant, item))
                return false;

            if (!socket.TryEject())
                return false;
        }

        applied = element;
        return true;
    }

    private IWorldElement? FindItem(EditorCommandDTO dto)
    {
        if (dto.ItemUid != Guid.Empty)
        {
            var byUid = V12.Core.References.ReferenceResolver.FindElementByUid(
                _session.World, dto.ItemUid);
            if (byUid != null)
                return byUid;
        }

        return dto.ItemId != 0L
            ? _session.World.FindElementById(dto.ItemId)
            : null;
    }

    private static IComponent? FindComponent(
        IWorldElement element,
        EditorCommandDTO dto)
    {
        if (dto.ComponentId != 0L)
        {
            var byId = element.Components.FirstOrDefault(c => c.Id == dto.ComponentId);
            if (byId != null)
                return byId;
        }

        if (string.IsNullOrWhiteSpace(dto.ComponentType))
            return null;

        return element.Components.FirstOrDefault(c =>
            string.Equals(c.GetType().Name, dto.ComponentType, StringComparison.Ordinal)
            || string.Equals(c.GetType().FullName, dto.ComponentType, StringComparison.Ordinal));
    }

    private static Type? ResolveType(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var type = Type.GetType(name);
        if (type != null)
            return type;

        string shortName = name.Split(',')[0].Trim();
        return AppDomain.CurrentDomain.GetAssemblies()
            .Select(assembly =>
            {
                try { return assembly.GetType(shortName); }
                catch { return null; }
            })
            .FirstOrDefault(found => found != null);
    }

    private bool TryApplySpawn(
        EditorCommandDTO dto,
        long playerId,
        bool requireAuthority,
        out IWorldElement? applied)
    {
        applied = null;

        if (dto.Element == null)
            return false;

        if (requireAuthority)
        {
            if (playerId == 0L || dto.ActorUid == Guid.Empty)
                return false;

            var actor = V12.Core.References.ReferenceResolver.FindElementByUid(
                _session.World, dto.ActorUid);
            if (actor == null
                || !CanPlayerWrite(actor, playerId))
                return false;
        }

        var parent = FindParent(dto);

        if (requireAuthority
            && parent != null
            && !CanPlayerWrite(parent, playerId))
            return false;

        var uid = dto.Element.Uid != Guid.Empty ? dto.Element.Uid : Guid.NewGuid();
        if (uid != Guid.Empty
            && V12.Core.References.ReferenceResolver.FindElementByUid(
                _session.World, uid) != null)
            return false;

        var element = requireAuthority
            ? BuildElement(
                dto.Element,
                uid,
                preserveIds: dto.PreserveIds
                    && dto.Element.Id != 0
                    && _session.World.FindElementById(dto.Element.Id) == null)
            : AncientCompressor.DecompressElement(dto.Element);

        if (element == null)
            return false;

        if (element.Uid == Guid.Empty)
            element.Uid = uid;

        if (parent != null)
            parent.AddChild(element);
        else
            _session.World.AddElement(element);

        if (requireAuthority && element.Uid != Guid.Empty)
            _authored[element.Uid] = playerId;

        if (!requireAuthority
            && dto.ActorUid != Guid.Empty
            && _session.LocalPlayerId != 0L)
        {
            var actor = V12.Core.References.ReferenceResolver.FindElementByUid(
                _session.World, dto.ActorUid);
            if (actor != null && _session.IsSimulatedLocally(actor))
                _session.Authorities.Assign(_session.World, element, _session.LocalPlayerId);
        }

        applied = element;
        return true;
    }

    private IWorldElement? FindParent(EditorCommandDTO dto)
    {
        if (dto.ParentUid != Guid.Empty)
        {
            var byUid = V12.Core.References.ReferenceResolver.FindElementByUid(
                _session.World, dto.ParentUid);
            if (byUid != null)
                return byUid;
        }

        return dto.ParentId != 0L
            ? _session.World.FindElementById(dto.ParentId)
            : null;
    }

    /// <summary>
    /// Strict parent lookup for a reparent. An empty uid and id mean the world
    /// root; a named parent that cannot be found rejects the command instead of
    /// silently moving the element to the root.
    /// </summary>
    private bool TryFindParent(EditorCommandDTO dto, out IWorldElement? parent)
    {
        parent = null;

        if (dto.ParentUid != Guid.Empty)
        {
            parent = V12.Core.References.ReferenceResolver.FindElementByUid(
                _session.World, dto.ParentUid);
            if (parent != null)
                return true;

            if (dto.ParentId != 0L)
            {
                parent = _session.World.FindElementById(dto.ParentId);
                return parent != null;
            }

            return false;
        }

        if (dto.ParentId != 0L)
        {
            parent = _session.World.FindElementById(dto.ParentId);
            return parent != null;
        }

        return true;
    }

    private static bool IsDescendantOf(IWorldElement candidate, IWorldElement ancestor)
    {
        for (var current = candidate; current != null; current = current.Parent)
        {
            if (ReferenceEquals(current, ancestor))
                return true;
        }

        return false;
    }

    /// <summary>
    /// Build a host-side element with fresh ids. A client's local id counter is
    /// unrelated to the host's, so the host must not adopt the sender's ids;
    /// the re-serialized spawn carries the host ids to every client.
    /// </summary>
    private static IWorldElement? BuildElement(
        ElementSyncDTO dto,
        Guid uid,
        bool preserveIds)
    {
        if (dto == null)
            return null;

        var element = new Element(dto.Name, dto.Description)
        {
            Uid = uid,
            LocalTransform = new TRS(dto.Position, dto.Rotation, dto.Scale),
        };

        if (preserveIds && dto.Id != 0L)
            element.Id = dto.Id;

        if (dto.Components != null)
        {
            foreach (var componentDto in dto.Components)
            {
                var component = AncientCompressor.DecompressComponent(componentDto);
                if (component != null)
                    element.Components.Add(component);
            }
        }

        if (dto.Children != null)
        {
            foreach (var childDto in dto.Children)
            {
                var child = BuildElement(
                    childDto,
                    childDto.Uid != Guid.Empty ? childDto.Uid : Guid.NewGuid(),
                    preserveIds);
                if (child != null)
                    element.AddChild(child);
            }
        }

        foreach (var component in element.Components)
        {
            try { component.OnAttach(element); } catch { }
        }

        return element;
    }

    private MessageDTO CreateSubtreeBroadcast(
        IWorldElement element,
        EditorCommandKind kind)
    {
        var parent = element.Parent;

        return new MessageDTO
        {
            Sender = new Uri("networkcables://worldhost"),
            MessageType = MessageType.Command,
            Message = Encode(new EditorCommandDTO
            {
                Kind = kind,
                WorldId = _session.World.Id,
                ElementUid = element.Uid,
                ElementId = element.Id,
                ParentUid = parent?.Uid ?? Guid.Empty,
                ParentId = parent?.Id ?? 0L,
                PreserveIds = true,
                Element = AncientCompressor.CompressElement(element),
            }),
        };
    }

    /// <summary>
    /// Host authority for an editor write. A client may edit what it simulates,
    /// plus subtrees it created through spawn/duplicate, which the host records
    /// here because those elements start out host-owned.
    /// </summary>
    private bool CanPlayerWrite(IWorldElement element, long playerId)
    {
        if (element == null)
            return false;

        if (_session.Authorities.CanWrite(
            _session.World, element, playerId, isHost: false))
            return true;

        return element.Uid != Guid.Empty
            && _authored.TryGetValue(element.Uid, out var author)
            && author == playerId;
    }

    private IWorldElement? FindElement(EditorCommandDTO dto)
    {
        if (dto.ElementUid != Guid.Empty)
        {
            var byUid = V12.Core.References.ReferenceResolver.FindElementByUid(
                _session.World, dto.ElementUid);
            if (byUid != null)
                return byUid;
        }

        return dto.ElementId != 0L
            ? _session.World.FindElementById(dto.ElementId)
            : null;
    }

    private static byte[] Encode(EditorCommandDTO dto)
    {
        var payload = AncientCompressor.Compress(dto);
        var bytes = new byte[Magic.Length + payload.Length];
        Magic.CopyTo(bytes, 0);
        payload.CopyTo(bytes, Magic.Length);
        return bytes;
    }

    private static bool TryDecode(byte[]? data, out EditorCommandDTO dto)
    {
        dto = null!;

        if (data == null || data.Length <= Magic.Length)
            return false;

        for (int i = 0; i < Magic.Length; i++)
        {
            if (data[i] != Magic[i])
                return false;
        }

        try
        {
            var payload = new byte[data.Length - Magic.Length];
            Array.Copy(data, Magic.Length, payload, 0, payload.Length);
            var decoded = AncientCompressor.Decompress<EditorCommandDTO>(payload);
            if (decoded == null)
                return false;

            dto = decoded;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _transport.CommandReceived -= OnCommandReceived;
        _transport.ServerMessage -= OnServerMessage;

        if (_ownsTransport && _transport is IDisposable disposable)
            disposable.Dispose();
    }
}
