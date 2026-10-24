using System.Runtime.Versioning;
using Ape.Core.Event;
using Ape.Core.Logging;
using Ape.Core.Network;
using Ape.Core.Replication;
using Ape.Core.Replication.Services;
using MessagePack;
using Microsoft.Extensions.DependencyInjection;

namespace Ape.Core.Tests;

/// <summary>
/// Outbound replica packets follow registration order, including when a tick starts during the initial sync.
/// </summary>
[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("windows")]
public sealed class ReplicaSendOrderTests
{
    private static readonly string[] RegistrationOrder = ["markers/orb", "markers/lamp", "markers/crate"];

    [Fact]
    public void Initial_sync_follows_registration_order()
    {
        var network = new RecordingNetwork();
        var manager = Start(network);
        foreach (var id in RegistrationOrder)
            manager.Register(new OrderProbe { Id = id });

        network.AddPeer("client");

        Assert.Equal(RegistrationOrder, ImageIds(network.Sent));
        var closing = Assert.Single(network.Sent, packet => packet[0] == (byte)ReplicaPacketType.SyncComplete);
        Assert.True(ReplicaPacketBuilder.TryParseSyncComplete(closing, out _, out var ids));
        Assert.Equal(RegistrationOrder, ids);
    }

    [Fact]
    public void A_tick_waits_until_the_initial_sync_pass_finishes()
    {
        var network = new RecordingNetwork { HoldFirstSend = true };
        var manager = Start(network);
        foreach (var id in RegistrationOrder)
            manager.Register(new OrderProbe { Id = id });

        var sync = new Thread(() => network.AddPeer("client"));
        var tick = new Thread(() =>
        {
            network.TickEntered.Set();
            manager.Tick();
        });
        sync.Start();
        Assert.True(network.Holding.Wait(TimeSpan.FromSeconds(2)), "The first sync send did not pause.");
        tick.Start();
        Assert.True(network.TickEntered.Wait(TimeSpan.FromSeconds(2)));
        Thread.Sleep(100);
        Assert.Equal(RegistrationOrder[0], Assert.Single(ImageIds(network.Sent)));

        network.Release.Set();
        Assert.True(sync.Join(TimeSpan.FromSeconds(2)));
        Assert.True(tick.Join(TimeSpan.FromSeconds(2)));
        Assert.Equal(RegistrationOrder, ImageIds(network.Sent).Take(RegistrationOrder.Length).ToArray());
    }

    private static ReplicaManager Start(RecordingNetwork network)
    {
        var manager = new ReplicaManager();
        manager.Initialize(new ServiceCollection()
            .AddSingleton<INetworkManager>(network)
            .AddSingleton<IEventManager>(new QuietEvents())
            .AddSingleton<ILogger>(new QuietLog())
            .BuildServiceProvider());
        return manager;
    }

    private static string[] ImageIds(IEnumerable<byte[]> packets)
    {
        var ids = new List<string>();
        foreach (var packet in packets)
        {
            if (packet.Length == 0 || packet[0] != (byte)ReplicaPacketType.FullSync)
                continue;
            Assert.True(ReplicaPacketBuilder.TryParsePacket(packet, out var id, out _, out _, out _));
            ids.Add(id);
        }

        return ids.ToArray();
    }

    [MessagePackObject]
    internal sealed class OrderProbe : Replica
    {
        [Key(1)]
        public int Revision { get; set; }
    }

    private sealed class RecordingNetwork : INetworkManager
    {
        private readonly List<string> _peers = new();
        private bool _holdPending = true;

        public List<byte[]> Sent { get; } = new();
        public bool HoldFirstSend { get; init; }
        public ManualResetEventSlim Holding { get; } = new(false);
        public ManualResetEventSlim Release { get; } = new(false);
        public ManualResetEventSlim TickEntered { get; } = new(false);

        public string LocalPeerId => "owner";
        public string PrincipalId => "owner";
        public string Role => "peer";
        public event Action<string, byte[]>? OnDataReceived;
        public event Action<string>? OnPeerConnected;
        public event Action<string>? OnPeerDisconnected;
        public event Action<PeerConnectionContext>? OnPeerIdentified;

        public void AddPeer(string peerId)
        {
            _peers.Add(peerId);
            OnPeerConnected?.Invoke(peerId);
        }

        public void StartServer(int port, string? peerName = null, string? role = null) { }
        public void Connect(string address, int port, string? peerName = null, string? role = null) { }
        public void Stop() { }
        public void Broadcast(byte[] data, bool reliable = true) { }
        public void Send(string peerId, byte[] data, bool reliable = true) => Send(peerId, data, reliable, null);

        public void Send(string peerId, byte[] data, bool reliable, Action<bool>? onFlushed)
        {
            Sent.Add(data);
            if (HoldFirstSend && _holdPending)
            {
                _holdPending = false;
                Holding.Set();
                Assert.True(Release.Wait(TimeSpan.FromSeconds(2)), "The held sync send was not released.");
            }

            onFlushed?.Invoke(true);
        }

        public bool TrySendBulk(string connectionId, byte[] data) => false;
        public void PollEvents() { }
        public bool TryGetPeer(string connectionId, out PeerConnectionContext peer)
        {
            peer = default;
            return false;
        }

        public IReadOnlyList<string> GetConnectedPeers() => _peers;
        public IEnumerable<string> GetLocalIPAddresses() => Array.Empty<string>();
        public string GetPreferredLocalIPAddress() => "127.0.0.1";
    }

    private sealed class QuietEvents : IEventManager
    {
        public void Subscribe<T>(string pluginId, Action<T> handler) where T : IEvent { }
        public void Unsubscribe<T>(string pluginId) where T : IEvent { }
        public void Publish(IEvent evt) { }
        public void DrainEventsFor(string pluginId) { }
    }

    private sealed class QuietLog : ILogger
    {
        public void LogDebug(string message) { }
        public void LogInfo(string message) { }
        public void LogWarning(string message) { }
        public void LogError(string message, Exception? ex = null) { }
    }
}
