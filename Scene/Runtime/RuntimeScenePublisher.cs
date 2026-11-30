using System.Text.Json;
using Ape.Core.Determinism;
using Ape.Core.Graph;
using Ape.Core.Runtime.Plugin;
using Ape.Core.Runtime.Plugin.Models;
using Ape.Core.Runtime.Service;
using Ape.Core.Scene.Commit;

namespace Ape.Core.Scene.Runtime;

/// <summary>
/// Late Publish participant: projects graph / plugin / service snapshots into the local runtime scene.
/// Writes only on fingerprint change. Tick stays free of scene I/O.
/// </summary>
internal sealed class RuntimeScenePublisher : IDeterministicFrameParticipant, IDeferredSceneProjection
{
    internal const string Id = "ape.runtime";

    private readonly IGraphRuntimeHub _graphs;
    private readonly IPluginStatusSource _plugins;
    private readonly IServiceStatusSource _services;
    private readonly ISceneRead _scene;
    private readonly Dictionary<string, string> _committed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _pending = new(StringComparer.Ordinal);
    private readonly HashSet<string> _pendingRemoves = new(StringComparer.Ordinal);

    public RuntimeScenePublisher(
        IGraphRuntimeHub graphs,
        IPluginStatusSource plugins,
        IServiceStatusSource services,
        ISceneRead scene)
    {
        _graphs = graphs;
        _plugins = plugins;
        _services = services;
        _scene = scene;
    }

    public string ParticipantId => Id;

    public FramePhase Phase => FramePhase.Publish;

    public int Order => int.MaxValue - 32;

    public void OnHostFrame(in FrameContext context, IFrameCommitBatch commits)
    {
        _pending.Clear();
        _pendingRemoves.Clear();
        var live = new HashSet<string>(StringComparer.Ordinal);
        ProjectGraphs(commits, live);
        ProjectPlugins(commits, live);
        ProjectServices(commits, live);
        RemoveStale(commits, live);
    }

    public void CommitPublished()
    {
        foreach (var pair in _pending)
            _committed[pair.Key] = pair.Value;
        foreach (var key in _pendingRemoves)
            _committed.Remove(key);
        _pending.Clear();
        _pendingRemoves.Clear();
    }

    public void AbandonPublished()
    {
        _pending.Clear();
        _pendingRemoves.Clear();
    }

    private void ProjectGraphs(IFrameCommitBatch commits, HashSet<string> live)
    {
        foreach (var snapshot in _graphs.Snapshot())
        {
            var key = RuntimeSceneKeys.Graph(snapshot.OwnerId, snapshot.PlanName);
            live.Add(key);
            if (Unchanged(key, snapshot.Fingerprint))
                continue;

            Ensure(commits, RuntimeSceneKeys.GraphTypeId, key);
            Set(commits, key, nameof(GraphRuntimeEntity.GraphOwnerId), snapshot.OwnerId);
            Set(commits, key, nameof(GraphRuntimeEntity.PlanName), snapshot.PlanName);
            Set(commits, key, nameof(GraphRuntimeEntity.CurrentState), snapshot.CurrentState);
            Set(commits, key, nameof(GraphRuntimeEntity.HsmStatesJson), Json(snapshot.HsmStates));
            Set(commits, key, nameof(GraphRuntimeEntity.PendingEventsJson), Json(snapshot.PendingEvents));
            Set(commits, key, nameof(GraphRuntimeEntity.TreeJson), GraphRuntimeDocument.Serialize(snapshot));
        }
    }

    private void ProjectPlugins(IFrameCommitBatch commits, HashSet<string> live)
    {
        foreach (var status in _plugins.GetPluginStatuses())
        {
            var id = string.IsNullOrWhiteSpace(status.PluginId) ? status.Name : status.PluginId;
            var key = RuntimeSceneKeys.Plugin(id);
            live.Add(key);
            var lastCrashUtc = status.LastCrashTime is { } crash
                ? crash.ToUniversalTime().ToString("O")
                : "";
            var fingerprint = string.Join('\n', status.PluginId, status.Name, status.State,
                status.LastError, status.CrashCount, status.ThreadAlive, lastCrashUtc);
            if (Unchanged(key, fingerprint))
                continue;

            Ensure(commits, RuntimeSceneKeys.PluginTypeId, key);
            Set(commits, key, nameof(PluginRuntimeEntity.PluginKey), status.PluginId);
            Set(commits, key, nameof(PluginRuntimeEntity.DisplayName), status.Name);
            Set(commits, key, nameof(PluginRuntimeEntity.State), status.State);
            Set(commits, key, nameof(PluginRuntimeEntity.LastError), status.LastError ?? "");
            Set(commits, key, nameof(PluginRuntimeEntity.CrashCount), status.CrashCount);
            Set(commits, key, nameof(PluginRuntimeEntity.ThreadAlive), status.ThreadAlive);
            Set(commits, key, nameof(PluginRuntimeEntity.LastCrashUtc), lastCrashUtc);
        }
    }

    private void ProjectServices(IFrameCommitBatch commits, HashSet<string> live)
    {
        foreach (var status in _services.GetServiceStatuses())
        {
            var key = RuntimeSceneKeys.Service(status.ServiceId);
            live.Add(key);
            var fingerprint = string.Join('\n', status.ServiceId, status.Name, status.Kind, status.State);
            if (Unchanged(key, fingerprint))
                continue;

            Ensure(commits, RuntimeSceneKeys.ServiceTypeId, key);
            Set(commits, key, nameof(ServiceRuntimeEntity.ServiceKey), status.ServiceId);
            Set(commits, key, nameof(ServiceRuntimeEntity.DisplayName), status.Name);
            Set(commits, key, nameof(ServiceRuntimeEntity.Kind), status.Kind);
            Set(commits, key, nameof(ServiceRuntimeEntity.State), status.State);
        }
    }

    private void RemoveStale(IFrameCommitBatch commits, HashSet<string> live)
    {
        List<string>? stale = null;
        foreach (var key in _committed.Keys)
        {
            if (live.Contains(key))
                continue;
            stale ??= [];
            stale.Add(key);
        }

        if (stale is null)
            return;

        foreach (var key in stale)
        {
            _pendingRemoves.Add(key);
            if (_scene.GetEntity(key) != null)
                commits.Enqueue(new RemoveRegisteredEntityCommitRequest(key));
        }
    }

    private bool Unchanged(string key, string fingerprint)
    {
        if (_committed.TryGetValue(key, out var previous) && previous == fingerprint)
            return true;
        _pending[key] = fingerprint;
        return false;
    }

    private void Ensure(IFrameCommitBatch commits, string typeId, string key)
    {
        if (_scene.GetEntity(key) is null)
            commits.Enqueue(new CreateRegisteredEntityCommitRequest(typeId, key));
    }

    private static void Set(IFrameCommitBatch commits, string key, string property, object value) =>
        commits.Enqueue(new SetSceneEntityPropertyCommitRequest(key, property, value));

    private static string Json(IReadOnlyList<string> values) =>
        JsonSerializer.Serialize(values, GraphRuntimeDocument.JsonOptions);
}
