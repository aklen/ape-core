namespace Ape.Core.Network;

/// <summary>
/// Network transport layer for ApeCore.
/// Provides RakNet-like UDP functionality with reliable/unreliable channels.
/// </summary>
public interface INetworkManager
{
    /// <summary>
    /// Process instance id. It can change on every start and is not the writer id.
    /// </summary>
    string LocalPeerId { get; }

    /// <summary>
    /// Durable writer id. A profile sends the fingerprint of its public key, not <see cref="LocalPeerId"/>.
    /// A checked handshake shows that this key is present. Signed lifecycle operations use it as authorship proof; reducer rules grant authority.
    /// </summary>
    string PrincipalId { get; }

    /// <summary>
    /// Network role of this instance ("server", "client", "peer").
    /// </summary>
    string Role { get; }

    /// <summary>
    /// Start the network manager as a server.
    /// </summary>
    /// <param name="port">Port to listen on</param>
    /// <param name="peerName">Optional human-readable peer name (from config/CLI)</param>
    /// <param name="role">Optional network role ("server", "client", "peer")</param>
    void StartServer(int port, string? peerName = null, string? role = null);

    /// <summary>
    /// Connect to a server as a client.
    /// </summary>
    /// <param name="address">Server address</param>
    /// <param name="port">Server port</param>
    /// <param name="peerName">Optional human-readable peer name (from config/CLI)</param>
    /// <param name="role">Optional network role ("server", "client", "peer")</param>
    void Connect(string address, int port, string? peerName = null, string? role = null);

    /// <summary>
    /// Keep dialing this endpoint until it is connected or <see cref="Untrack"/> removes it.
    /// A listener may already be running. The same host and port are one target.
    /// </summary>
    void Track(string host, int port, string? principal = null)
    {
    }

    /// <summary>
    /// Drop a desired endpoint. An in-flight dial is ignored when it finishes. A live connection stays until it drops.
    /// </summary>
    void Untrack(string host, int port)
    {
    }

    /// <summary>
    /// Backoff after a failed dial or a dropped desired connection.
    /// The first attempt is immediate. Each later wait starts at <paramref name="initial"/> and doubles up to <paramref name="maximum"/>.
    /// </summary>
    void SetReconnect(TimeSpan initial, TimeSpan maximum)
    {
    }

    /// <summary>
    /// How often the selected transport should prove that a connection is still alive.
    /// Zero leaves that transport's own default. Call this before <see cref="StartServer"/> or <see cref="Connect"/>.
    /// </summary>
    void SetKeepAlive(TimeSpan interval)
    {
    }

    /// <summary>The port the listener actually bound. Zero when this instance is not listening.</summary>
    int BoundPort => 0;

    /// <summary>
    /// Who may open an inbound session. Call this before <see cref="StartServer"/>.
    /// An omitted list is not a call: every inbound socket stays welcome.
    /// </summary>
    void SetAdmit(AdmitPolicy policy)
    {
    }

    /// <summary>
    /// Stop the network manager and disconnect all peers.
    /// </summary>
    void Stop();

    /// <summary>
    /// Send data to all connected peers.
    /// </summary>
    /// <param name="data">Data to send</param>
    /// <param name="reliable">Whether to use reliable delivery</param>
    void Broadcast(byte[] data, bool reliable = true);

    /// <summary>
    /// Send data to a specific peer.
    /// </summary>
    /// <param name="peerId">Target peer identifier (string)</param>
    /// <param name="data">Data to send</param>
    /// <param name="reliable">Whether to use reliable delivery</param>
    void Send(string peerId, byte[] data, bool reliable = true);

    /// <summary>
    /// Send to one peer and report whether a reliable payload reached the transport retransmission queue.
    /// A true result is not a remote acknowledgement.
    /// </summary>
    void Send(string peerId, byte[] data, bool reliable, Action<bool>? onFlushed)
    {
        Send(peerId, data, reliable);
        onFlushed?.Invoke(true);
    }

    /// <summary>
    /// Try to admit one bulk packet to the selected transport's bounded queue.
    /// A successful return transfers an owned copy to the transport; it does not
    /// acknowledge remote receipt, application, or durable storage.
    /// </summary>
    /// <param name="connectionId">Current connection identifier used for addressing.</param>
    /// <param name="data">Packet to copy into the transport queue.</param>
    /// <returns><see langword="true"/> when admitted; otherwise <see langword="false"/> so the caller can retry.</returns>
    bool TrySendBulk(string connectionId, byte[] data);

    /// <summary>
    /// Process network events. Should be called regularly.
    /// </summary>
    void PollEvents();

    /// <summary>
    /// Fired when data is received from any peer.
    /// Callback receives: (peerId, data)
    /// </summary>
    event Action<string, byte[]>? OnDataReceived;

    /// <summary>
    /// Fired when a peer connects.
    /// </summary>
    event Action<string>? OnPeerConnected;

    /// <summary>
    /// Fired when a peer disconnects.
    /// </summary>
    event Action<string>? OnPeerDisconnected;

    /// <summary>
    /// Fired when a connection first binds the remote durable principal.
    /// A later claim on that same connection does not fire.
    /// </summary>
    event Action<PeerConnectionContext>? OnPeerIdentified;

    /// <summary>
    /// The principal claimed for a live connection.
    /// The connection id remains the socket slot used for sending.
    /// </summary>
    bool TryGetPeer(string connectionId, out PeerConnectionContext peer);

    /// <summary>
    /// Get all currently connected peer IDs.
    /// </summary>
    IReadOnlyList<string> GetConnectedPeers();

    /// <summary>
    /// Get all local IPv4 addresses from network interfaces.
    /// Excludes loopback (127.0.0.1) and link-local addresses.
    /// </summary>
    /// <returns>List of local IP addresses</returns>
    IEnumerable<string> GetLocalIPAddresses();

    /// <summary>
    /// Get the preferred local IP address for network communication.
    /// Prefers non-loopback, non-link-local IPv4 addresses.
    /// Returns the first active ethernet/wifi adapter IP.
    /// </summary>
    /// <returns>Preferred IP address or "127.0.0.1" as fallback</returns>
    string GetPreferredLocalIPAddress();
}
