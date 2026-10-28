namespace Ape.Core.Replication;

/// <summary>
/// Manages the lifecycle and synchronization of Replica instances across the network.
/// </summary>
public interface IReplicaManager
{
    void Register(IReplica replica);

    void Unregister(string replicaId);

    IReplica? GetReplica(string replicaId);

    void Tick();

    void OnNetworkData(string peerId, byte[] data);

    string GetLocalPeerId();

    void Subscribe(string pathPattern);

    void Unsubscribe(string pathPattern);

    /// <summary>
    /// Move a replica that was registered under one id onto the id its payload carries.
    /// Does not send a delete. Used when a mount stored the scene object under another key.
    /// </summary>
    void Retarget(string registeredId, string wireId) { }

    /// <summary>
    /// Scene key for an owner's source path. <c>self</c> and <c>local</c> keep the source path.
    /// The default has no mounts, so a remote owner keeps the source path too.
    /// </summary>
    string? SceneKeyFor(string owner, string sourcePath) =>
        string.IsNullOrWhiteSpace(owner) || string.IsNullOrEmpty(sourcePath) ? null : sourcePath;
}
