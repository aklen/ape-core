using Ape.Core.Aether;
using Ape.Core.Config;
using Ape.Core.Config.Models;
using Ape.Core.Runtime.Service;
using Ape.Core.Event;
using Ape.Core.Event.Models;
using Ape.Core.Logging;
using Ape.Core.Network;
using Ape.Core.Replication;
using Ape.Core.Scene;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.Concurrent;

namespace Ape.Core.Replication.Services;

/// <summary>
/// Manages the lifecycle and synchronization of Replica instances.
/// Handles serialization, network transport, and property change notifications.
/// Also implements ICoreService for direct registration in the DI container.
/// </summary>
public class ReplicaManager : IReplicaManager, ICoreService
{
    public string ServiceId => "core-replica-manager";
    public string Name => "Replica Manager";

    private readonly ConcurrentDictionary<string, IReplica> _replicas = new();
    private readonly object _orderGate = new();
    private readonly List<string> _registrationOrder = new();
    private ReplicaApplyJournal? _applyJournal;
    private INetworkManager _networkManager = null!;  // Set in Initialize()
    private IEventManager _eventManager = null!;      // Set in Initialize()
    private ILogger _logger = null!;                   // Set in Initialize()
    private IReplicaAccessControlService? _accessControl;  // Optional; null = broadcast to all
    private readonly object _tickLock = new();

    // Direct callbacks for replica events (bypasses EventManager queue system)
    public Action<ReplicaReceivedEvent>? OnReplicaReceivedCallback { get; set; }
    public Action<ReplicaDeletedEvent>? OnReplicaDeletedCallback { get; set; }

    // ICoreService implementation
    public void Register(IServiceCollection serviceCollection)
    {
        // Register this instance as the IReplicaManager singleton
        serviceCollection.AddSingleton<IReplicaManager>(this);
    }

    public void Initialize(IServiceProvider services)
    {
        // Get dependencies from DI
        _networkManager = services.GetRequiredService<INetworkManager>();
        _eventManager = services.GetRequiredService<IEventManager>();
        _logger = services.GetRequiredService<ILogger>();
        _accessControl = services.GetService<IReplicaAccessControlService>();

        _outbound.PeerImageFlushed = TryCloseSet;
        var root = services.GetService<IStartupConfig>()?.Root;
        var modules = services.GetService<IModuleTable>();
        var journalPath = modules?.GetModuleSection(root, SceneModuleIds.ModuleId)?.GetString("replicaJournalPath");
        if (!string.IsNullOrWhiteSpace(journalPath))
            _applyJournal = ReplicaApplyJournal.CreateNew(journalPath);
        _logger.LogDebug($"[ReplicaManager] Initialize called (NetworkManager HashCode: {_networkManager.GetHashCode()})");
        _logger.LogDebug("[ReplicaManager] Subscribing to NetworkManager events");

        // Unsubscribe first to prevent duplicate registrations if Initialize is called multiple times
        // NOTE: This only works if networkManager is the SAME instance!
        _networkManager.OnDataReceived -= OnNetworkData;
        _networkManager.OnPeerDisconnected -= OnPeerDisconnected;
        _networkManager.OnPeerConnected -= OnPeerConnected;
        _networkManager.OnPeerIdentified -= OnPeerIdentified;

        // Now subscribe
        _networkManager.OnDataReceived += OnNetworkData;
        _networkManager.OnPeerDisconnected += OnPeerDisconnected;
        _networkManager.OnPeerConnected += OnPeerConnected;
        _networkManager.OnPeerIdentified += OnPeerIdentified;

        _logger.LogDebug("[ReplicaManager] Event subscriptions complete");
    }

    public void Start(CancellationToken cancellationToken)
    {
        // ReplicaManager has no background tasks (Tick() called by main loop)
    }

    public void Stop()
    {
        _applyJournal?.Dispose();
        _applyJournal = null;
        // Unsubscribe from events on shutdown
        if (_networkManager != null)
        {
            _networkManager.OnDataReceived -= OnNetworkData;
            _networkManager.OnPeerDisconnected -= OnPeerDisconnected;
            _networkManager.OnPeerConnected -= OnPeerConnected;
            _networkManager.OnPeerIdentified -= OnPeerIdentified;
        }
    }

    private readonly HashSet<string> _syncedPeers = new();
    private readonly HashSet<string> _setClosed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _setCloseInFlight = new(StringComparer.Ordinal);
    private readonly object _setGate = new();
    private readonly object _deleteGate = new();
    private readonly Dictionary<string, Dictionary<string, PendingDelete>> _pendingDeletes = new(StringComparer.Ordinal);
    private readonly ReplicaFieldOutbound _outbound = new();
    private readonly Dictionary<string, string> _placements = new(StringComparer.Ordinal);

    private void OnPeerIdentified(PeerConnectionContext peer)
    {
        _accessControl?.NotePrincipal(peer.ConnectionId, peer.PrincipalId);
        _accessControl?.ApplyImplicitSubscribe(peer.ConnectionId);
        RequestMounts(peer.ConnectionId);
    }

    private void OnPeerConnected(string peerId)
    {
        _accessControl?.RegisterPeer(peerId);
        _accessControl?.ApplyImplicitSubscribe(peerId);
        RequestMounts(peerId);

        // Prevent duplicate initial sync if OnPeerConnected fires multiple times
        // CRITICAL: Must add to HashSet AND call SendInitialSync inside the same lock!
        lock (_syncedPeers)
        {
            if (_syncedPeers.Contains(peerId))
            {
                _logger.LogWarning($"[ReplicaManager] Peer {peerId} already synced - ignoring duplicate OnPeerConnected event");
                _logger.LogWarning($"[ReplicaManager] Call stack:\n{Environment.StackTrace}");
                return;
            }
            _syncedPeers.Add(peerId);

            _logger.LogInfo($"[ReplicaManager] Peer {peerId} connected - sending initial sync (call #{(_syncedPeers.Count)})");
            PushOwned(ReplicaPacketType.FullSync, peerId);
            TryCloseSet(peerId);
        }
    }

    private void OnPeerDisconnected(string peerId)
    {
        _logger.LogInfo($"[ReplicaManager] Peer {peerId} disconnected");
        _accessControl?.UnregisterPeer(peerId);
        _outbound.ForgetPeer(peerId);
        lock (_deleteGate)
            _pendingDeletes.Remove(peerId);
        lock (_setGate)
        {
            _setClosed.Remove(peerId);
            _setCloseInFlight.Remove(peerId);
        }

        // Remove from synced peers list
        lock (_syncedPeers)
        {
            _syncedPeers.Remove(peerId);
        }

        // NetworkManager already handles removing the peer from its connection list
        // No need to clean up replicas - they remain for reconnection scenarios
    }

    public void Register(IReplica replica)
    {
        if (_replicas.TryAdd(replica.Id, replica))
        {
            // Set ownership if not already set (locally created replicas)
            if (string.IsNullOrEmpty(replica.OwnerId))
            {
                replica.OwnerId = _networkManager.LocalPeerId;
                _logger.LogInfo($"Registered LOCAL replica: {replica.Id} ({replica.GetType().Name}) - Owner: {replica.OwnerId}");
            }
            // else
            // {
            //     _logger.LogInfo($"Registered REMOTE replica: {replica.Id} ({replica.GetType().Name}) - Owner: {replica.OwnerId}");
            // }

            // Inject EventManager dependency into replica
            replica.EventManager = _eventManager;

            // Snapshot initial state for change detection
            replica.SnapshotProperties();

            // Publish registration event
            _eventManager.Publish(new ReplicaRegisteredEvent
            {
                ReplicaId = replica.Id,
                ReplicaType = replica.GetType().Name,
                IsLocal = replica.IsLocal  // Keep for now, will remove later
            });

            // Only broadcast if we own this replica. An Aether entity leaves on its own wire.
            bool weOwnThis = replica.OwnerId == _networkManager.LocalPeerId;
            Remember(replica.Id);
            if (!replica.DoNotReplicate)
                _applyJournal?.Register(replica.Id);
            if (weOwnThis && !SkipPublication(replica) && replica is Replica tracked)
                PushReplica(tracked, ReplicaPacketType.Create, onlyPeer: null);
        }
        else
        {
            _logger.LogWarning($"Replica {replica.Id} already registered");
        }
    }

    public void Unregister(string replicaId)
    {
        if (_replicas.TryRemove(replicaId, out var replica))
        {
            Forget(replicaId);
            _logger.LogInfo($"Unregistered replica: {replicaId}");

            _eventManager.Publish(new ReplicaUnregisteredEvent
            {
                ReplicaId = replicaId
            });

            _outbound.ForgetReplica(replicaId);

            if (SkipPublication(replica))
                return;

            var packet = ReplicaPacketBuilder.BuildDeletePacket(replicaId);
            foreach (var peerId in RecipientList(replica.UniquePath))
                QueueDelete(peerId, replicaId, packet);
        }
    }

    public IReplica? GetReplica(string replicaId)
    {
        _replicas.TryGetValue(replicaId, out var replica);
        return replica;
    }

    public void Tick()
    {
        lock (_tickLock)
        {
            // Serialize and send only changed replicas that we own
            var localPeerId = _networkManager.LocalPeerId;
            foreach (var replica in InRegistrationOrder().Where(r => r.OwnerId == localPeerId))
            {
                if (SkipPublication(replica) || replica is not Replica tracked)
                    continue;

                try
                {
                    PushReplica(tracked, ReplicaPacketType.FullSync, onlyPeer: null);
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Error serializing replica {replica.Id}", ex);
                }
            }
        }

        foreach (var peerId in _networkManager.GetConnectedPeers())
            TryCloseSet(peerId);
        FlushDeletes();
    }

    /// <summary>
    /// Send to recipients based on access control. If no access control or GetSubscribedPeers returns null, broadcast.
    /// </summary>
    private void SendToRecipients(string replicaPath, byte[] packet)
    {
        var recipients = _accessControl?.GetSubscribedPeers(replicaPath);
        if (recipients == null)
        {
            _networkManager.Broadcast(packet, reliable: true);
            return;
        }
        foreach (var peerId in recipients)
        {
            _networkManager.Send(peerId, packet, reliable: true);
        }
    }

    private void PushOwned(ReplicaPacketType imageType, string? onlyPeer)
    {
        lock (_tickLock)
            PushOwnedCore(imageType, onlyPeer);
    }

    private void PushOwnedCore(ReplicaPacketType imageType, string? onlyPeer)
    {
        var localPeerId = _networkManager.LocalPeerId;
        var count = 0;
        foreach (var replica in InRegistrationOrder())
        {
            if (replica.OwnerId != localPeerId || SkipPublication(replica) || replica is not Replica tracked)
                continue;
            PushReplica(tracked, imageType, onlyPeer);
            count++;
        }

        if (onlyPeer != null)
            _logger.LogInfo($"[ReplicaManager] Sent initial sync to peer {onlyPeer}: {count} replicas (owned by {localPeerId})");
    }

    private void PushReplica(Replica replica, ReplicaPacketType imageType, string? onlyPeer)
    {
        if (replica.DoNotReplicate)
            return;

        var recipients = RecipientList(replica.UniquePath);
        if (onlyPeer != null)
        {
            if (!recipients.Contains(onlyPeer, StringComparer.Ordinal))
                return;
            recipients = new[] { onlyPeer };
        }

        if (recipients.Count == 0)
            return;

        _applyJournal?.Send(replica.Id);
        _outbound.Pump(replica, recipients, imageType, Deliver);
    }

    private IReadOnlyList<string> RecipientList(string replicaPath)
    {
        var subscribed = _accessControl?.GetSubscribedPeers(replicaPath);
        if (subscribed != null)
            return subscribed;
        return _networkManager.GetConnectedPeers();
    }

    private void QueueDelete(string peerId, string replicaId, byte[] packet)
    {
        lock (_deleteGate)
        {
            if (!_pendingDeletes.TryGetValue(peerId, out var byReplica))
            {
                byReplica = new Dictionary<string, PendingDelete>(StringComparer.Ordinal);
                _pendingDeletes[peerId] = byReplica;
            }

            byReplica[replicaId] = new PendingDelete(packet);
        }

        FlushDeletes();
    }

    private void FlushDeletes()
    {
        var outgoing = new List<(string PeerId, string ReplicaId, byte[] Packet)>();
        lock (_deleteGate)
        {
            foreach (var (peerId, byReplica) in _pendingDeletes)
            {
                foreach (var (replicaId, pending) in byReplica)
                {
                    if (pending.InFlight)
                        continue;
                    pending.InFlight = true;
                    outgoing.Add((peerId, replicaId, pending.Packet));
                }
            }
        }

        foreach (var item in outgoing)
        {
            Deliver(item.PeerId, item.Packet, flushed =>
            {
                lock (_deleteGate)
                {
                    if (!_pendingDeletes.TryGetValue(item.PeerId, out var byReplica))
                        return;
                    if (!byReplica.TryGetValue(item.ReplicaId, out var pending))
                        return;
                    if (!flushed)
                    {
                        pending.InFlight = false;
                        return;
                    }

                    byReplica.Remove(item.ReplicaId);
                    if (byReplica.Count == 0)
                        _pendingDeletes.Remove(item.PeerId);
                }
            });
        }
    }

    private sealed class PendingDelete
    {
        public PendingDelete(byte[] packet) => Packet = packet;

        public byte[] Packet { get; }
        public bool InFlight { get; set; }
    }

    private void Deliver(string peerId, byte[] packet, Action<bool> onFlushed)
    {
        try
        {
            _networkManager.Send(peerId, packet, true, onFlushed);
        }
        catch (Exception ex)
        {
            _logger.LogError($"Error sending replica state to peer {peerId}", ex);
            onFlushed(false);
        }
    }

    public void OnNetworkData(string peerId, byte[] data)
    {
        try
        {
            if (ReplicaPacketBuilder.IsPluginHandledPacket(data))
                return;
            if (AetherWire.IsStatePacket(data))
                return;

            // Parse packet type
            if (!ReplicaPacketBuilder.TryParsePacketType(data, out var packetType))
            {
                _logger.LogWarning($"Received packet with invalid type from peer {peerId}");
                return;
            }

            // Handle Delete packet separately (no payload)
            if (packetType == ReplicaPacketType.Delete)
            {
                if (!ReplicaPacketBuilder.TryParseId(data, out var replicaId))
                {
                    _logger.LogWarning($"Received invalid Delete packet from peer {peerId}");
                    return;
                }

                HandleDeletePacket(replicaId);
                return;
            }

            // Handle Subscribe/Unsubscribe control plane
            if (packetType == ReplicaPacketType.Subscribe || packetType == ReplicaPacketType.Unsubscribe)
            {
                HandleControlPacket(peerId, packetType, data);
                return;
            }

            if (packetType == ReplicaPacketType.Update)
            {
                ApplyPropertyUpdate(peerId, data);
                return;
            }

            if (packetType == ReplicaPacketType.SyncComplete)
            {
                ApplySyncComplete(peerId, data);
                return;
            }

            // Handle Create/FullSync packets (full replica payload)
            if (!ReplicaPacketBuilder.TryParsePacket(data, out var parsedReplicaId, out var ownerId, out var typeName, out var payload))
            {
                _logger.LogWarning($"Received invalid packet from peer {peerId}: parsing failed");
                return;
            }

            if (AcceptedSceneKey(peerId, parsedReplicaId) == null)
            {
                _logger.LogDebug($"[ReplicaManager] Dropped {parsedReplicaId} from {peerId}: no matching subscription");
                return;
            }

            if (_replicas.TryGetValue(parsedReplicaId, out var replica))
            {
                if (HandledByAether(replica))
                {
                    _logger.LogWarning($"[ReplicaManager] Replica '{parsedReplicaId}' is projected by Aether — skip");
                    return;
                }

                // Update existing replica
                _logger.LogDebug($"Received {packetType} packet for existing replica '{parsedReplicaId}' - deserializing...");
                using (SceneMutationScope.Begin())
                    replica.Deserialize(payload);
                _logger.LogInfo($"✅ Updated replica: {replica.GetType().Name} (ID: {parsedReplicaId}, Owner: {ownerId})");

                // PropertyChangedEvent is now automatically generated by individual Replica classes
                // via their property setters (e.g., Device.DeviceData setter) - no manual event generation needed!
            }
            else
            {
                // Create new replica from network
                _logger.LogDebug($"Replica '{parsedReplicaId}' NOT FOUND in _replicas dictionary (count: {_replicas.Count})");
                HandleCreatePacket(parsedReplicaId, ownerId, typeName, payload, peerId, packetType);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError($"Error processing network data from peer {peerId}", ex);
        }
    }

    private void ApplyPropertyUpdate(string peerId, byte[] data)
    {
        if (!ReplicaPacketBuilder.TryParsePropertyUpdate(data, out var replicaId, out _, out var fields))
        {
            _logger.LogWarning($"Received invalid Update packet from peer {peerId}");
            return;
        }

        if (AcceptedSceneKey(peerId, replicaId) == null)
            return;

        if (!_replicas.TryGetValue(replicaId, out var replica))
        {
            _logger.LogDebug($"Received Update for unknown replica {replicaId}");
            return;
        }

        if (replica is not Replica tracked || HandledByAether(replica))
        {
            if (HandledByAether(replica))
                _logger.LogWarning($"[ReplicaManager] Replica '{replicaId}' is projected by Aether — skip");
            return;
        }

        using (SceneMutationScope.Begin())
        {
            foreach (var field in fields)
            {
                tracked.ApplySyncField(field.Name, field.Encoded);
                _applyJournal?.Update(replicaId, field.Name);
            }
        }

        _logger.LogDebug($"Updated {fields.Count} field(s) on replica {replicaId}");
    }

    private void TryCloseSet(string peerId)
    {
        string[] ids;
        lock (_setGate)
        {
            if (_setClosed.Contains(peerId) || _setCloseInFlight.Contains(peerId))
                return;

            var owned = OwnedFor(peerId);
            foreach (var replica in owned)
            {
                if (!_outbound.HasFlushedImage(replica.Id, peerId))
                    return;
            }

            _setCloseInFlight.Add(peerId);
            ids = owned.Select(replica => replica.Id).ToArray();
        }

        var packet = ReplicaPacketBuilder.BuildSyncComplete(_networkManager.LocalPeerId, ids);
        Deliver(peerId, packet, flushed =>
        {
            lock (_setGate)
            {
                _setCloseInFlight.Remove(peerId);
                if (flushed)
                    _setClosed.Add(peerId);
            }
        });
    }

    private List<Replica> OwnedFor(string peerId)
    {
        var owned = new List<Replica>();
        var localPeerId = _networkManager.LocalPeerId;
        foreach (var replica in InRegistrationOrder())
        {
            if (replica.OwnerId != localPeerId || SkipPublication(replica) || replica is not Replica tracked)
                continue;
            if (!RecipientList(tracked.UniquePath).Contains(peerId, StringComparer.Ordinal))
                continue;
            owned.Add(tracked);
        }

        return owned;
    }

    private void ApplySyncComplete(string peerId, byte[] data)
    {
        if (!ReplicaPacketBuilder.TryParseSyncComplete(data, out var ownerId, out var replicaIds))
        {
            _logger.LogWarning($"Received invalid sync completion from peer {peerId}");
            return;
        }

        if (ownerId == _networkManager.LocalPeerId)
            return;

        var keep = new HashSet<string>(replicaIds, StringComparer.Ordinal);
        var stale = new List<string>();
        foreach (var replica in InRegistrationOrder())
        {
            if (replica.OwnerId == ownerId && !keep.Contains(replica.Id))
                stale.Add(replica.Id);
        }

        foreach (var replicaId in stale)
            HandleDeletePacket(replicaId);

        _logger.LogInfo($"[ReplicaManager] Sync completion from {ownerId}: kept {keep.Count}, removed {stale.Count}");
    }

    private void HandleControlPacket(string peerId, ReplicaPacketType packetType, byte[] data)
    {
        if (_accessControl == null)
        {
            _logger.LogDebug($"[ReplicaManager] Ignoring {packetType} - no access control service");
            return;
        }

        if (!ReplicaPacketBuilder.TryParsePathPattern(data, out var pathPattern))
        {
            _logger.LogWarning($"Received invalid {packetType} packet from peer {peerId}");
            return;
        }

        if (packetType == ReplicaPacketType.Subscribe)
        {
            if (_accessControl.TrySubscribe(peerId, pathPattern, out var denyReason, "read"))
            {
                _logger.LogInfo($"[ReplicaManager] Peer {peerId} subscribed to {pathPattern}");
                PushOwned(ReplicaPacketType.FullSync, peerId);
            }
            else
                _logger.LogWarning($"[ReplicaManager] Peer {peerId} subscribe denied: {denyReason}");
        }
        else
        {
            _accessControl.Unsubscribe(peerId, pathPattern);
            _logger.LogInfo($"[ReplicaManager] Peer {peerId} unsubscribed from {pathPattern}");
        }
    }

    private void HandleDeletePacket(string replicaId)
    {
        if (_replicas.TryGetValue(replicaId, out var existing) && HandledByAether(existing))
        {
            _logger.LogWarning($"[ReplicaManager] Replica '{replicaId}' is projected by Aether — skip delete");
            return;
        }

        if (_replicas.TryRemove(replicaId, out var replica))
        {
            Forget(replicaId);
            var sceneKey = replicaId;
            lock (_placements)
            {
                if (_placements.Remove(replicaId, out var placed))
                    sceneKey = placed;
            }
            var replicaType = replica.GetType().Name;
            var ownerId = replica.OwnerId;

            _logger.LogInfo($"Remote replica deleted: {replicaId} ({replicaType})");

            var deleteEvent = new ReplicaDeletedEvent
            {
                ReplicaId = sceneKey,
                ReplicaType = replicaType,
                OwnerId = ownerId
            };

            // Direct callback (immediate, no queue!)
            OnReplicaDeletedCallback?.Invoke(deleteEvent);

            // Also publish to EventManager for plugins that still use it
            _eventManager.Publish(deleteEvent);

            // Also publish the legacy unregistered event for backward compatibility
            _eventManager.Publish(new ReplicaUnregisteredEvent
            {
                ReplicaId = replicaId
            });
        }
        else
        {
            _logger.LogDebug($"Received Delete packet for unknown replica {replicaId}");
        }
    }

    private void Remember(string id)
    {
        lock (_orderGate)
        {
            if (!_registrationOrder.Contains(id))
                _registrationOrder.Add(id);
        }
    }

    private void Forget(string id)
    {
        lock (_orderGate)
            _registrationOrder.Remove(id);
    }

    private IReplica[] InRegistrationOrder()
    {
        string[] ids;
        lock (_orderGate)
            ids = _registrationOrder.ToArray();

        var ordered = new List<IReplica>(ids.Length);
        foreach (var id in ids)
        {
            if (_replicas.TryGetValue(id, out var replica))
                ordered.Add(replica);
        }

        return ordered.ToArray();
    }

    private void HandleCreatePacket(string replicaId, string ownerId, string typeName, byte[] payload, string peerId, ReplicaPacketType packetType)
    {
        _logger.LogDebug($"Received {packetType} packet for replica '{replicaId}' of type '{typeName}' from peer {peerId}");

        var sceneKey = AcceptedSceneKey(peerId, replicaId) ?? replicaId;
        if (sceneKey != replicaId)
        {
            lock (_placements)
                _placements[replicaId] = sceneKey;
        }

        var replicaEvent = new ReplicaReceivedEvent
        {
            ReplicaId = replicaId,
            OwnerId = ownerId,
            TypeName = typeName,
            Payload = payload,
            SenderId = peerId,
            SceneKey = sceneKey == replicaId ? "" : sceneKey
        };

        // Direct callback (immediate, no queue!)
        OnReplicaReceivedCallback?.Invoke(replicaEvent);

        // Also publish to EventManager for plugins that still use it
        _eventManager.Publish(replicaEvent);
    }

    public string GetLocalPeerId()
    {
        return _networkManager.LocalPeerId;
    }

    public string? SceneKeyFor(string owner, string sourcePath)
    {
        if (_accessControl == null)
            return ReplicaMount.Resolve([], LocalPrincipal(), owner, sourcePath);
        return _accessControl.SceneKeyFor(LocalPrincipal(), owner, sourcePath);
    }

    private string LocalPrincipal() =>
        string.IsNullOrEmpty(_networkManager.PrincipalId)
            ? _networkManager.LocalPeerId
            : _networkManager.PrincipalId;

    public void Retarget(string registeredId, string wireId)
    {
        if (string.IsNullOrEmpty(registeredId) || string.IsNullOrEmpty(wireId) || registeredId == wireId)
            return;
        if (!_replicas.TryRemove(registeredId, out var replica))
            return;
        Forget(registeredId);
        _replicas[wireId] = replica;
        Remember(wireId);
    }

    private void RequestMounts(string connectionId)
    {
        if (_accessControl == null)
            return;
        var local = LocalPrincipal();
        foreach (var path in _accessControl.MountRequests(local, _accessControl.PrincipalOf(connectionId)))
        {
            var packet = ReplicaPacketBuilder.BuildControlPacket(ReplicaPacketType.Subscribe, path);
            _networkManager.Send(connectionId, packet, reliable: true);
            _logger.LogDebug($"[ReplicaManager] Sent Subscribe for {path} to {connectionId}");
        }
    }

    private string? AcceptedSceneKey(string peerId, string sourcePath)
    {
        if (_accessControl == null)
            return sourcePath;
        return _accessControl.Place(LocalPrincipal(), _accessControl.PrincipalOf(peerId), sourcePath);
    }

    public void Subscribe(string pathPattern)
    {
        var packet = ReplicaPacketBuilder.BuildControlPacket(ReplicaPacketType.Subscribe, pathPattern);
        _networkManager.Broadcast(packet, reliable: true);
        _logger.LogDebug($"[ReplicaManager] Sent Subscribe for {pathPattern}");
    }

    private static bool HandledByAether(IReplica replica) =>
        replica is Replica handled && handled.IsHandledByAether;

    private static bool SkipPublication(IReplica replica) =>
        replica.DoNotReplicate || HandledByAether(replica);

    public void Unsubscribe(string pathPattern)
    {
        var packet = ReplicaPacketBuilder.BuildControlPacket(ReplicaPacketType.Unsubscribe, pathPattern);
        _networkManager.Broadcast(packet, reliable: true);
        _logger.LogDebug($"[ReplicaManager] Sent Unsubscribe for {pathPattern}");
    }
}
